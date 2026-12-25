using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Flatpak unter Linux (ab 0.78.0): suchen, installieren, entfernen und auflisten, für alle Benutzer oder nur für einen.
/// Die Kennung „org.example.App@max“ meint die Installation des Benutzers max, ohne Zusatz gilt sie für alle.
/// </summary>
public static partial class Flatpak
{
    private const string Exe = "/usr/bin/flatpak";
    public const string Flathub = "flathub";
    // Adresse laut Einrichtungsanleitung von Flathub.
    private const string FlathubRepo = "https://dl.flathub.org/repo/flathub.flatpakrepo";

    public static bool Installed => OperatingSystem.IsLinux() && File.Exists(Exe);

    /// <summary>Letzter bekannter Stand für den Dialog „Software installieren“; null = noch nicht gelesen.</summary>
    public static FlatpakDto? State { get; private set; }

    public sealed record User(string Name, string Uid, string Home);
    public sealed record App(string Id, string Name, string Version, string Origin, long? Size);

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9._@-]{0,63}$")] private static partial Regex UserName();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")] private static partial Regex RemoteName();
    [GeneratedRegex(@"^([0-9]+(?:[.,][0-9]+)?)\s*([kKMGT]?)B$")] private static partial Regex SizeText();

    /// <summary>„org.example.App@max“ in Kennung und Benutzer.</summary>
    internal static (string App, string? User) Split(string package) => package.IndexOf('@') is var at and > 0 ? (package[..at], package[(at + 1)..]) : (package, null);
    internal static string Join(string app, string? user) => user is null ? app : app + "@" + user;

    // ---------- Benutzer ----------

    /// <summary>Echte Benutzer aus der passwd: keine Dienstkonten, mit Anmeldung und vorhandenem Ordner.</summary>
    internal static List<User> People(IEnumerable<string> passwd, Func<string, bool> exists)
        => passwd.Select(l => l.Split(':')).Where(f => f.Length >= 7 && int.TryParse(f[2], out var uid) && uid is >= 1000 and not (65534 or 65535) && UserName().IsMatch(f[0])
                && f[5].StartsWith('/') && f[5] != "/" && !f[6].EndsWith("/nologin", StringComparison.Ordinal) && !f[6].EndsWith("/false", StringComparison.Ordinal) && exists(f[5]))
            .Select(f => new User(f[0], f[2], f[5])).DistinctBy(u => u.Name).ToList();

    public static async Task<List<User>> UsersAsync()
    {
        var list = new List<string>();
        try { list.AddRange(File.ReadLines("/etc/passwd")); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        // Benutzer aus einer Domäne stehen nicht in der passwd, haben aber einen Ordner unter /home.
        try
        {
            var known = list.Select(l => l.Split(':')).Where(f => f.Length > 5).Select(f => f[5]).ToHashSet(StringComparer.Ordinal);
            var others = Directory.GetDirectories("/home").Where(d => !known.Contains(d)).Select(d => Path.GetFileName(d)!).Where(n => UserName().IsMatch(n)).Take(50).ToArray();
            if (others.Length > 0) list.AddRange((await UnixPackages.RunAsync("/usr/bin/getent", ["passwd", .. others], TimeSpan.FromSeconds(10), stdoutOnly: true)).Output.Split('\n'));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return People(list, Directory.Exists);
    }

    /// <summary>Hat der Benutzer eigene Flatpaks? Sonst muss niemand flatpak in seinem Namen starten.</summary>
    private static bool HasOwn(User user)
    {
        try { return Directory.Exists(Path.Combine(user.Home, ".local/share/flatpak/app")) && Directory.EnumerateFileSystemEntries(Path.Combine(user.Home, ".local/share/flatpak/app")).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // ---------- Aufrufe ----------

    private static readonly Dictionary<string, string> Utf8 = new() { ["LC_ALL"] = "C.UTF-8", ["LANG"] = "C.UTF-8" };

    /// <summary>Programm und Argumente: für alle als root, für einen Benutzer in dessen Namen und mit dessen Umgebung statt der des Agents.</summary>
    internal static (string File, string[] Args) Call(User? user, Func<string, bool> exists, IReadOnlyDictionary<string, string?> proxy, params string[] args)
    {
        if (user is null) return (Exe, args);
        var runtime = "/run/user/" + user.Uid;
        var env = new List<string> { "HOME=" + user.Home, "USER=" + user.Name, "LOGNAME=" + user.Name, "PATH=/usr/local/bin:/usr/bin:/bin", "LC_ALL=C.UTF-8", "LANG=C.UTF-8" };
        if (exists(runtime)) env.Add("XDG_RUNTIME_DIR=" + runtime);
        if (exists(runtime + "/bus")) env.Add($"DBUS_SESSION_BUS_ADDRESS=unix:path={runtime}/bus");
        env.AddRange(proxy.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => $"{p.Key}={p.Value}"));
        var runuser = exists("/usr/sbin/runuser") ? "/usr/sbin/runuser" : "/sbin/runuser";
        return (runuser, ["-u", user.Name, "--", "/usr/bin/env", "-i", .. env, Exe, .. args]);
    }

    private static (string File, string[] Args) Call(User? user, params string[] args)
        => Call(user, Path.Exists, new[] { "http_proxy", "https_proxy", "no_proxy" }.ToDictionary(n => n, Environment.GetEnvironmentVariable), args);

    private static async Task<(int Code, string Output)> RunAsync(User? user, TimeSpan timeout, bool stdoutOnly, params string[] args)
    {
        var (file, all) = Call(user, args);
        return await UnixPackages.RunAsync(file, all, timeout, Utf8, stdoutOnly);
    }

    private static string Scope(User? user) => user is null ? "--system" : "--user";

    private static async Task<List<string>> RemotesAsync(User? user)
        => (await RunAsync(user, TimeSpan.FromSeconds(20), true, "remotes", Scope(user), "--columns=name")).Output.Split('\n').Select(l => l.Trim()).Where(l => RemoteName().IsMatch(l)).Distinct().ToList();

    // ---------- Lesen ----------

    /// <summary>Quellen und Benutzer für den Dialog neu lesen.</summary>
    public static async Task<FlatpakDto?> RefreshAsync()
        => State = Installed ? new FlatpakDto(await RemotesAsync(null), [.. (await UsersAsync()).Select(u => u.Name)]) : null;

    /// <summary>Installierte Programme (ohne Laufzeiten), für alle und je Benutzer.</summary>
    public static async Task<List<SoftwareDto>> ListAsync()
    {
        var list = new List<SoftwareDto>();
        if (!Installed) return list;
        foreach (var user in (User?[])[null, .. (await UsersAsync()).Where(HasOwn)])
        {
            var (code, output) = await RunAsync(user, TimeSpan.FromSeconds(30), true, "list", Scope(user), "--app", "--columns=application,version,name,origin,size");
            if (code != 0) Platform.Gaps.Note();
            list.AddRange(ParseApps(output).Select(a => new SoftwareDto("flatpak|" + Join(a.Id, user?.Name), a.Name, a.Version.Length > 0 ? a.Version : null, Store(a.Origin), null, "flatpak",
                user is null ? "machine" : "user", user?.Name, null, a.Size, true, Detail: a.Id)));
        }
        return list;
    }

    /// <summary>Anzeigename der Quelle.</summary>
    internal static string Store(string origin) => origin switch { Flathub => "Flathub", "flathub-beta" => "Flathub Beta", "" => "Flatpak", _ => origin };

    /// <summary>„Kennung, Version, Name, Quelle, Größe“, durch Tabulatoren getrennt.</summary>
    internal static List<App> ParseApps(string output)
        => Rows(output).Select(f => new App(f[0], At(f, 2) is { Length: > 0 } n ? n : f[0], At(f, 1), At(f, 3), Bytes(At(f, 4)))).DistinctBy(a => a.Id).ToList();

    /// <summary>„Kennung, Name, Beschreibung, Version, Quellen (durch Komma getrennt)“.</summary>
    internal static List<AppVersionDto> ParseSearch(string output)
        => Rows(output).Select(f => new AppVersionDto(At(f, 1) is { Length: > 0 } n ? n : f[0], f[0], At(f, 3), null, "flatpak", false, At(f, 2) is { Length: > 0 } d ? d : null,
            Origin: string.Join(',', At(f, 4).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(r => RemoteName().IsMatch(r))))).DistinctBy(a => a.Id).ToList();

    private static IEnumerable<string[]> Rows(string output)
        => output.Split('\n').Select(l => l.TrimEnd('\r').Split('\t').Select(c => c.Trim()).ToArray()).Where(f => f.Length > 1 && f[0].Contains('.') && !f[0].Contains('@') && UnixPackages.ValidName(f[0]));
    private static string At(string[] f, int i) => f.ElementAtOrDefault(i) ?? "";

    /// <summary>„512.3 MB“. Zwischen Zahl und Einheit steht oft ein geschütztes Leerzeichen.</summary>
    internal static long? Bytes(string text)
        => SizeText().Match(text.Replace('\u00A0', ' ')) is { Success: true } m && double.TryParse(m.Groups[1].Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? (long)Math.Round(n * Math.Pow(1000, "KMGT".IndexOf(m.Groups[2].Value.ToUpperInvariant() is { Length: > 0 } u ? u : " ", StringComparison.Ordinal) + 1)) : null;

    public static async Task<List<AppVersionDto>> SearchAsync(string q)
    {
        var (_, output) = await RunAsync(null, TimeSpan.FromSeconds(40), true, "search", "--columns=application,name,description,version,remotes", "--", q);
        var hits = ParseSearch(output);
        // Nichts gefunden liegt oft an der fehlenden Quelle, die soll der Dialog dann anbieten.
        if (hits.Count == 0) { await RefreshAsync(); return hits; }
        var installed = ParseApps((await RunAsync(null, TimeSpan.FromSeconds(20), true, "list", "--system", "--app", "--columns=application,version,name")).Output).ToDictionary(a => a.Id);
        return hits.Select(h => installed.TryGetValue(h.Id, out var a) ? h with { Installed = true, Version = a.Version } : h).ToList();
    }

    /// <summary>Ausstehende Updates, für alle und je Benutzer.</summary>
    public static async Task<List<AppVersionDto>> UpdatesAsync()
    {
        var list = new List<AppVersionDto>();
        foreach (var user in (User?[])[null, .. (await UsersAsync()).Where(HasOwn)])
        {
            var updates = UnixPackages.ParseFlatpaks((await RunAsync(user, TimeSpan.FromMinutes(3), true, "remote-ls", Scope(user), "--updates", "--columns=application,version,name")).Output);
            if (updates.Count == 0) continue;
            var local = UnixPackages.ParseFlatpaks((await RunAsync(user, TimeSpan.FromSeconds(30), true, "list", Scope(user), "--columns=application,version,name")).Output);
            list.AddRange(updates.Select(u => new AppVersionDto(user is null ? u.Value.Name : $"{u.Value.Name} ({user.Name})", Join(u.Key, user?.Name), local.GetValueOrDefault(u.Key).Version ?? "",
                New(u.Value.Version, local.GetValueOrDefault(u.Key).Version), "flatpak")));
        }
        return list;
    }

    /// <summary>Laufzeiten bekommen neue Stände oft ohne neue Versionsnummer.</summary>
    private static string New(string version, string? installed) => version.Length == 0 || version == installed ? "neuer Stand" : version;

    // ---------- Ändern ----------

    /// <summary>„--from=flathub“ aus dem Dialog; null = nichts angegeben, leer = ungültig.</summary>
    internal static string? Remote(string[] extra) => extra is [] ? null : extra is [var one] && one.StartsWith("--from=", StringComparison.Ordinal) && RemoteName().IsMatch(one[7..]) ? one[7..] : "";

    public static async Task<(PackageCommand? Command, string? Error)> CommandAsync(string package, string verb, string[] extra)
    {
        var (app, name) = Split(package);
        User? user = null;
        if (name is not null && (user = (await UsersAsync()).FirstOrDefault(u => u.Name == name)) is null) return (null, $"Den Benutzer „{name}“ gibt es auf diesem Gerät nicht.");
        string[] args;
        if (verb == "install")
        {
            var remote = Remote(extra);
            if (remote == "") return (null, "Ungültige Quelle.");
            var remotes = await RemotesAsync(null);
            remote ??= remotes.Contains(Flathub) || remotes.Count == 0 ? Flathub : remotes[0];
            if (user is null && !remotes.Contains(remote)) return (null, remote == Flathub ? "Flathub ist auf diesem Gerät noch nicht eingerichtet." : $"Die Quelle „{remote}“ gibt es auf diesem Gerät nicht.");
            // Für einen Benutzer zählen nur dessen eigene Quellen.
            if (user is not null && !(await RemotesAsync(user)).Contains(remote))
            {
                if (remote != Flathub) return (null, $"Die Quelle „{remote}“ ist nur für alle Benutzer eingerichtet, nicht für „{user.Name}“.");
                if (await AddFlathubAsync(user) is { } error) return (null, error);
            }
            args = ["install", Scope(user), "-y", "--noninteractive", "--or-update", remote, app];
        }
        else args = [verb == "uninstall" ? "uninstall" : "update", Scope(user), "-y", "--noninteractive", app];
        var (file, all) = Call(user, args);
        return (new PackageCommand(file, all, "flatpak", c => c == 0, Utf8), null);
    }

    /// <summary>Neu installieren aus der Quelle, aus der das Programm kommt. Vorab laden kann Flatpak nichts, aber nachsehen, ob es das Programm dort noch gibt.</summary>
    internal static async Task<(ReinstallPlan? Plan, string? Error)> ReinstallAsync(string package, PackageCommand? remove)
    {
        var (app, name) = Split(package);
        var user = name is null ? null : (await UsersAsync()).FirstOrDefault(u => u.Name == name);
        var apps = ParseApps((await RunAsync(user, TimeSpan.FromSeconds(30), true, "list", Scope(user), "--columns=application,version,name,origin,size")).Output);
        if (apps.FirstOrDefault(a => a.Id == app)?.Origin is not { } origin || !RemoteName().IsMatch(origin)) return (null, "Flatpak findet dieses Programm auf dem Gerät nicht.");
        PackageCommand Make(params string[] args) { var (file, all) = Call(user, args); return new PackageCommand(file, all, "flatpak", c => c == 0, Utf8); }
        return (new ReinstallPlan(remove is null ? null : Make("remote-info", Scope(user), origin, app), remove,
            Make(["install", Scope(user), "-y", "--noninteractive", .. remove is null ? (string[])["--reinstall"] : ["--or-update"], origin, app])), null);
    }

    /// <summary>Flathub als Quelle einrichten, für alle oder für einen Benutzer. Gibt die Fehlermeldung zurück oder null.</summary>
    public static async Task<string?> AddFlathubAsync(User? user = null)
    {
        if (!Installed) return "Flatpak ist auf diesem Gerät nicht installiert.";
        var (code, output) = await RunAsync(user, TimeSpan.FromMinutes(2), false, "remote-add", Scope(user), "--if-not-exists", Flathub, FlathubRepo);
        if (user is null) await RefreshAsync();
        return code == 0 ? null : "Flathub ließ sich nicht einrichten: " + (output.Split('\n').LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? $"Code {code}");
    }
}
