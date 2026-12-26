using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Was zum Neuinstallieren eines Programms nacheinander läuft.</summary>
/// <param name="Fetch">Lädt das neue Paket und prüft es, solange das alte Programm noch da ist. null = kann die Paketverwaltung nicht.</param>
/// <param name="Remove">null = darüber installieren.</param>
/// <param name="AsUser">Alles im Konto des angemeldeten Benutzers.</param>
/// <param name="Present">Ist das Programm noch da? Manche Deinstallationen melden sich fertig, bevor sie es sind.</param>
internal sealed record ReinstallPlan(PackageCommand? Fetch, PackageCommand? Remove, PackageCommand Install, bool AsUser = false, Func<Task<bool>>? Present = null, string? Note = null);

/// <summary>Stellt die Befehle zum Neuinstallieren zusammen, je nach Paketverwaltung (ab 0.84.0).</summary>
internal static partial class AppReinstall
{
    internal const int NoInstaller = unchecked((int)0x8A150010), BadArguments = unchecked((int)0x8A150002);

    /// <summary>Führt etwas aus, das nur nachsieht. true = im Konto des angemeldeten Benutzers.</summary>
    internal delegate Task<(int Code, string Output)> Ask(PackageCommand command, bool asUser);

    /// <param name="folder">Dorthin lädt, was vorab geladen wird und keinen eigenen Zwischenspeicher hat.</param>
    public static async Task<(ReinstallPlan? Plan, string? Error)> PlanAsync(string id, bool clean, bool asUser, string folder)
    {
        var (manager, package) = id.Split(':', 2) is [var m, var p] ? (m, p) : ("", "");
        if (!Reinstall.Allows(id, clean ? Reinstall.Clean : Reinstall.Over))
            return (null, Reinstall.Modes(manager).Count == 0 ? "Über diese Quelle kann Bastion nur aktualisieren." : "Diese Paketverwaltung kann ein vorhandenes Programm nicht darüber installieren. Möglich ist hier nur, es erst zu deinstallieren.");
        var (install, error) = await AppManagers.CommandAsync(id, "install", null, asUser);
        if (install is null) return (null, error);
        var (remove, stuck) = clean ? await AppManagers.CommandAsync(id, "uninstall", null, asUser) : (null, null);
        if (clean && remove is null) return (null, stuck);
        if (manager == "winget") return await WingetAsync(package, install, remove, asUser, folder, AskAsync);
        if (UnixPackages.Names.Contains(manager)) return await UnixAsync(manager, package, install, remove, folder);

        var source = PackageSources.Find(manager)!;
        if (!clean) return source.Command("install", package, null, ["--force"]) is { } forced ? (new ReinstallPlan(null, null, forced), null) : (null, "Das unterstützt diese Paketquelle nicht.");
        // Solche Pakete laden ihr Installationsprogramm oft erst beim Einspielen. Prüfen lässt sich vorher nur, ob es das Paket noch gibt.
        IReadOnlyList<string> versions;
        try { versions = await source.VersionsAsync(package); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return (null, $"Die Paketquelle antwortet nicht: {ex.Message} Das Programm ist unverändert installiert."); }
        return versions.Count == 0 ? (null, "Die Paketquelle bietet dieses Paket nicht mehr an. Das Programm ist unverändert installiert.")
            : (new ReinstallPlan(null, remove, install, Note: "Das Paket gibt es in der Paketquelle. Vorab herunterladen lässt es sich hier nicht."), null);
    }

    private static async Task<(int, string)> AskAsync(PackageCommand command, bool asUser)
    {
        if (!asUser || !OperatingSystem.IsWindows()) return await AppManagers.RunAsync(command.File, command.Args, TimeSpan.FromMinutes(5));
        var output = new OutputLog();
        return (await InstallJobs.RunAsUserAsync(output, command), output.ToString());
    }

    // ---------- Windows ----------

    /// <summary>
    /// „--force“ installiert auch, was schon da ist; ohne den Schalter macht winget daraus eine Aktualisierung. Ist das Programm nur für den angemeldeten
    /// Benutzer da, muss auch alles in dessen Konto laufen, sonst wäre es danach doppelt da.
    /// </summary>
    internal static async Task<(ReinstallPlan? Plan, string? Error)> WingetAsync(string package, PackageCommand install, PackageCommand? remove, bool asUser, string folder, Ask ask)
    {
        var list = install with { Args = ["list", "--id", package, "--exact", "--accept-source-agreements", "--disable-interactivity"] };
        PackageCommand As(PackageCommand c, bool user) => c with { File = user ? "winget" : install.File, Args = [.. c.Args.Select((a, i) => i > 0 && c.Args[i - 1] == "--scope" ? user ? "user" : "machine" : a)] };
        if ((await ask(As(list, asUser), asUser)).Code == WingetUpgrade.NotFound)
        {
            if (asUser) return (null, "Winget findet dieses Programm beim angemeldeten Benutzer nicht.");
            try { asUser = (await ask(As(list, true), true)).Code == 0; }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
            {
                return (null, "Für alle Benutzer findet winget dieses Programm nicht. Vermutlich ist es nur für einen Benutzer installiert oder wurde inzwischen entfernt. Bitte noch einmal versuchen, wenn dieser Benutzer angemeldet ist.");
            }
            if (!asUser) return (null, "Winget findet dieses Programm auf dem Gerät nicht.");
        }
        var user = asUser;
        // Heruntergeladen wird immer als System, der Benutzer darf in den Ordner nicht schreiben.
        var fetch = install with
        {
            Args = ["download", "--id", package, "--exact", "--download-directory", folder, "--scope", user ? "user" : "machine", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"],
            IsOk = c => c == 0,
        };
        return (new ReinstallPlan(remove is null ? null : fetch, remove is null ? null : As(remove, user), As(install, user) with { Args = [.. As(install, user).Args, "--force"] }, user,
            async () => (await ask(As(list, user), user)).Code == 0), null);
    }

    /// <summary>Derselbe Download ohne „--scope“, für Pakete, die dazu nichts angeben.</summary>
    internal static PackageCommand Probe(PackageCommand install, string package, string folder)
        => install with { Args = ["download", "--id", package, "--exact", "--download-directory", folder, "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], IsOk = c => c == 0 };

    /// <summary>Beschreibt die mitgeladene Paketbeschreibung eine Installation nur für einen Benutzer?</summary>
    internal static bool ForUserOnly(string folder)
    {
        try { return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.yaml", SearchOption.AllDirectories).Any(f => UserScope().IsMatch(File.ReadAllText(f))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    [GeneratedRegex(@"^[\s-]*Scope:\s*[""']?user", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex UserScope();

    // ---------- Linux und Mac ----------

    private static async Task<(ReinstallPlan? Plan, string? Error)> UnixAsync(string manager, string package, PackageCommand install, PackageCommand? remove, string folder)
    {
        if (remove is not null && await SoftwareActions.RemovalProblemAsync(manager, package) is { } problem) return (null, problem);
        if (manager == "flatpak") return await Flatpak.ReinstallAsync(package, remove);
        if (manager == "snap") return await SnapStore.ReinstallAsync(package, install, remove!, folder);
        // dnf spielt mit „reinstall“ nur dieselbe Version noch einmal ein. Gibt es eine neuere, steht die alte oft gar nicht mehr in der Quelle.
        var newer = manager == "dnf" && (await UnixPackages.RunAsync("/usr/bin/dnf", ["-q", "check-update", "--", package], TimeSpan.FromMinutes(5))).Code == 100;
        var (fetch, over) = Args(manager, package, install.Args, newer);
        return (new ReinstallPlan(remove is null ? null : install with { Args = fetch }, remove, remove is null ? install with { Args = over } : install), null);
    }

    /// <summary>Argumente zum Herunterladen und zum Darüberinstallieren, abgeleitet aus denen zum Installieren.</summary>
    internal static (string[] Fetch, string[] Over) Args(string manager, string package, string[] install, bool newer = false)
    {
        // Steht „install“ mittendrin, bleibt davor alles, wie es ist (bei apt die Regeln für geänderte Konfigurationsdateien, bei Homebrew der Aufruf als Besitzer).
        string[] Swap(params string[] with) { var at = Array.LastIndexOf(install, "install"); return [.. install[..at], .. with, .. install[(at + 1)..]]; }
        return manager switch
        {
            "apt" => (Swap("install", "--reinstall", "--download-only"), Swap("install", "--reinstall")),
            "dnf" => (Swap(newer ? "upgrade" : "reinstall", "--downloadonly"), Swap(newer ? "upgrade" : "reinstall")),
            "zypper" => (Swap("install", "--force", "--download-only"), Swap("install", "--force")),
            // Ohne „--needed“ spielt pacman auch ein, was schon aktuell ist.
            "pacman" => (["-Sw", "--noconfirm", "--", package], ["-S", "--noconfirm", "--", package]),
            "cask" => (Swap("fetch"), Swap("reinstall", "--force")),
            "brew" => (Swap("fetch"), Swap("reinstall")),
            _ => throw new ArgumentOutOfRangeException(nameof(manager)),
        };
    }

    [GeneratedRegex(@"^(?:Reinstallation of \S+ is not possible|Skipping \S+, it is not installed)", RegexOptions.Multiline)] private static partial Regex AptSkipped();

    /// <summary>apt meldet Erfolg, auch wenn es das Paket nirgends mehr gibt und deshalb nichts tut.</summary>
    internal static string? Skipped(PackageCommand command, string output)
        => command.Tool == "apt-get" && AptSkipped().IsMatch(output) ? "Die Paketquellen des Geräts bieten dieses Paket nicht mehr an." : null;
}
