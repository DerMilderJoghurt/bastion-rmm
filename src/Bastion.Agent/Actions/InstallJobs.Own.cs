using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Bastion.Agent.Channels;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Eigene Pakete (ab 0.98.0): laden, ohne cmd und PowerShell starten, das Ergebnis in der Programmliste nachsehen und die Dateien wieder löschen.</summary>
public sealed partial class InstallJobs
{
    internal OwnPackageOrders? OwnFiles { get; init; }
    /// <summary>So lange darf der Eintrag in der Programmliste nach der Installation auf sich warten lassen. Manche Setups starten nur ein zweites und hören dann auf.</summary>
    private static readonly TimeSpan ListedWithin = TimeSpan.FromSeconds(90);
    /// <summary>So lange darf eine Deinstallation nachlaufen, die sich schon fertig gemeldet hat.</summary>
    private static readonly TimeSpan GoneWithin = TimeSpan.FromMinutes(10);
    private const int NotElevated = 740, ProductGone = 1605;

    private static string OwnRoot => Path.Combine(AgentPaths.DefaultDataDirectory(), "own-packages");

    internal (string Id, string Text) Enqueue(OwnPackageOrder order, IReadOnlyDictionary<string, string> args)
    {
        var op = order.Action switch { InstallActions.Upgrade => "appupgrade", InstallActions.Uninstall => "appuninstall", _ => "appinstall" };
        // Maßgeblich ist der unterschriebene Auftrag, nicht was daneben steht.
        var clean = args.Where(a => a.Key is "runAs" or "session" or "why" && a.Value.Length <= 300).ToDictionary();
        (clean["op"], clean["id"], clean["name"]) = (op, order.Package, order.Name);
        var job = FromArgs(NewId(), op, order.Name, clean);
        (job.Order, job.Version, job.Output.Secrets) = (order, order.Action == InstallActions.Uninstall ? null : order.Version, order.Secrets);
        return Add(job);
    }

    /// <param name="Error">null = hat geklappt.</param>
    /// <param name="Note">Hinweis bei einem Erfolg.</param>
    internal sealed record OwnOutcome(string? Error, int? Code = null, bool Restart = false, string? Note = null, SoftwareDto? Program = null);

    private Task RunOwnAsync(InstallJob job)
    {
        if (job.Order is { } order && OwnFiles is { } files && OperatingSystem.IsWindows()) return RunOwnAsync(job, order, files);
        Done(job, false, null, "Der Auftrag ist nicht mehr vollständig. Bitte noch einmal starten.");
        return Task.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private async Task RunOwnAsync(InstallJob job, OwnPackageOrder order, OwnPackageOrders files)
    {
        await FreeAsync(job);
        string? folder = null;
        uint? asUser = null;
        [SupportedOSPlatform("windows")]
        Task<OwnOutcome> Once() => order.Action == InstallActions.Uninstall ? OwnUninstallAsync(job, order, folder!, asUser) : OwnInstallAsync(job, order, folder!, asUser);
        try
        {
            asUser = job.RunAs == "user" ? SessionFor(job.Session) ?? throw new InvalidOperationException("Es ist niemand am Bildschirm angemeldet.") : null;
            folder = OwnFolder(asUser);
            var problem = order.Files.Count > 0 ? await files.LoadAsync(order, folder, job.Output.Line, CancellationToken.None) : null;
            var outcome = problem is not null ? new(problem) : await RepeatAsync(job, Once, o => o.Error is not null && IsBusy(OwnPackaging.Manager, o.Code, o.Error, job.Log));
            if (outcome.Restart) RestartNeeded?.Invoke(job.Id);
            Done(job, outcome.Error is null, outcome.Code, outcome.Error ?? outcome.Note, outcome.Program);
        }
        finally { if (folder is not null) OwnDelete(folder); }
    }

    /// <summary>Frischer Ordner, in den nur der Dienst und Administratoren schreiben dürfen. Läuft das Setup als Benutzer, darf der nur lesen.</summary>
    [SupportedOSPlatform("windows")]
    private string OwnFolder(uint? session)
    {
        // Reste eines Laufs, den ein Neustart beendet hat.
        if (Directory.Exists(OwnRoot)) foreach (var old in Directory.EnumerateDirectories(OwnRoot)) OwnDelete(old);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        void Allow(SecurityIdentifier who, FileSystemRights rights) => security.AddAccessRule(new(who, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        Allow(new(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
        Allow(new(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
        if (session is { } id && Remote.Windows.WindowsSessions.List().Where(s => s.Id == id).Select(s => s.User).FirstOrDefault() is { Length: > 0 } account)
        {
            using var user = UserFiles.Open(account);
            Allow(new(user.Sid), FileSystemRights.ReadAndExecute);
        }
        var folder = new DirectoryInfo(Path.Combine(OwnRoot, Guid.NewGuid().ToString("N")[..8]));
        folder.Create(security);
        return folder.FullName;
    }

    private void OwnDelete(string folder)
    {
        // Ein Setup kann noch einen Augenblick weiterlaufen und seine eigene Datei offen halten.
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Delete(folder, true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 5) { logger.LogWarning("Dateien eines eigenen Pakets bleiben bis zum nächsten Mal liegen: {Message}", ex.Message); return; }
                Thread.Sleep(1000);
            }
        }
    }

    // ---------- Installieren ----------

    [SupportedOSPlatform("windows")]
    private async Task<OwnOutcome> OwnInstallAsync(InstallJob job, OwnPackageOrder order, string folder, uint? session)
    {
        var before = ProgramMatch.Find(SoftwareActions.Collect() ?? [], order.Match);
        if (before is not null) job.Output.Line($"[hinweis] Vorher installiert: {before.Name} {before.Version}");
        var same = order.ProductCode is { } code && before?.Id.EndsWith("|" + code, StringComparison.OrdinalIgnoreCase) == true;
        var (file, args) = OwnCommands.Install(order, folder, same);
        var ran = await OwnRunAsync(job, order, file, args, folder, session);
        if (ran.Error is not null || order.Unlisted) return ran;
        // Erst die Programmliste zeigt, ob wirklich etwas installiert wurde.
        SoftwareDto? after = null;
        for (var end = DateTime.UtcNow + ListedWithin; ; await Task.Delay(3000))
        {
            after = ProgramMatch.Find(SoftwareActions.Collect() ?? [], order.Match);
            if (after is not null && !OwnCommands.Unchanged(order, before, after) || DateTime.UtcNow > end) break;
        }
        if (after is null) return ran with { Error = $"Das Installationsprogramm meldet Erfolg, „{order.Match.InstalledAs ?? order.Name}“ steht nicht in der Programmliste." };
        job.Output.Line($"[hinweis] Jetzt installiert: {after.Name} {after.Version}");
        if (OwnCommands.Unchanged(order, before, after))
        {
            if (!ran.Restart && order.Shown is not null) return ran with { Error = $"Das Installationsprogramm meldet Erfolg, in der Programmliste steht aber weiter Version {after.Version}." };
            job.Output.Line("[hinweis] Die Version in der Programmliste ist dieselbe wie vorher.");
        }
        return ran with { Program = after };
    }

    // ---------- Deinstallieren ----------

    [SupportedOSPlatform("windows")]
    private async Task<OwnOutcome> OwnUninstallAsync(InstallJob job, OwnPackageOrder order, string folder, uint? session)
    {
        var program = order.Unlisted ? null : ProgramMatch.Find(SoftwareActions.Collect() ?? [], order.Match);
        if (program is null && !order.Unlisted) return new(null, Note: $"„{order.Name}“ war schon nicht mehr installiert.");
        if (program is not null)
        {
            job.Output.Line($"[hinweis] Deinstalliert wird: {program.Name} {program.Version}");
            // Was nur ein Benutzer installiert hat, gehört ihm. Mit den Rechten des Dienstes fände die Deinstallation seine Einträge nicht.
            var prefix = program.Id.Split('|')[0];
            session = !prefix.StartsWith("HKU:", StringComparison.Ordinal) ? null : SoftwareActions.Session(prefix)?.Id;
            if (session is null && prefix.StartsWith("HKU:", StringComparison.Ordinal)) return new($"„{program.Name}“ gehört einem Benutzer, der nicht angemeldet ist. Es lässt sich nur deinstallieren, solange er angemeldet ist.");
            if (session is not null) job.RunAs = "user";
        }
        var command = OwnCommands.Uninstall(order, program, folder, program is null ? null : SoftwareActions.OwnUninstaller(program.Id));
        if (command is null)
        {
            if (program is null) return new($"Für „{order.Name}“ stehen am Paket keine Parameter zum Deinstallieren. Trag sie dort ein.");
            // Ohne eigene Parameter gilt der Weg, den das Programm selbst kennt.
            var quiet = await SoftwareActions.UninstallAsync(new Dictionary<string, string> { ["id"] = program.Id }, job.Output);
            job.Log = quiet.Log is null ? job.Log : OutputLog.Hide(quiet.Log, order.Secrets);
            return new(quiet.Error, quiet.Code, quiet.Code is 3010 or 1641);
        }
        var ran = await OwnRunAsync(job, order, command.Value.File, command.Value.Arguments, folder, session);
        if (ran.Code == ProductGone) return new(null, ran.Code, Note: $"„{order.Name}“ war schon nicht mehr installiert.");
        if (ran.Error is not null || program is null || ran.Restart) return ran;
        // Inno Setup und NSIS arbeiten in einer Kopie weiter, damit sie sich selbst löschen können. Fertig ist es erst, wenn der Eintrag weg ist.
        for (var end = DateTime.UtcNow + GoneWithin; SoftwareActions.Listed(program.Id); await Task.Delay(1000))
            if (DateTime.UtcNow > end) return ran with { Error = $"Das Deinstallationsprogramm von „{program.Name}“ meldet Erfolg, das Programm ist aber noch eingetragen." };
        return ran;
    }

    // ---------- Starten ----------

    [SupportedOSPlatform("windows")]
    private async Task<OwnOutcome> OwnRunAsync(InstallJob job, OwnPackageOrder order, string file, string arguments, string folder, uint? session)
    {
        // In den Paketordner darf der Benutzer nicht schreiben, also auch kein Protokoll.
        var logFile = session is null ? Path.Combine(folder, "bastion-protokoll.log") : null;
        var full = logFile is null ? arguments : OwnCommands.WithLog(order.Kind, file, arguments, logFile);
        job.Output.Line($"[start] {Path.GetFileName(file)} {arguments} runAs={(session is null ? "System" : "Benutzer")}");
        var limit = TimeSpan.FromMinutes(order.TimeoutMinutes);
        var clock = Stopwatch.StartNew();
        int? exit;
        try
        {
            if (session is { } id)
            {
                exit = await new WindowsUserSession(id) { Hidden = true }.RunAsync(file, [full], limit);
                if (clock.Elapsed >= limit) exit = null;
            }
            else
            {
                var (code, _) = await job.Output.RunAsync(new ProcessStartInfo(file, full) { WorkingDirectory = Path.GetDirectoryName(file) }, limit);
                exit = clock.Elapsed >= limit ? null : code;
            }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == NotElevated) { return new("Das Installationsprogramm braucht Administratorrechte, die der angemeldete Benutzer nicht hat. Stell „Ausführen als“ auf „System“.", NotElevated); }
        catch (System.ComponentModel.Win32Exception ex) { return new($"„{Path.GetFileName(file)}“ startet nicht: {ex.Message}", ex.NativeErrorCode); }
        finally { if (InstallerLog.Take(logFile) is { } text) job.Log = OutputLog.Hide(text, order.Secrets); }
        job.Output.Line($"[ende] {(exit is null ? "abgebrochen" : $"Exit-Code {exit}")} nach {(clock.Elapsed.TotalMinutes < 2 ? $"{(int)clock.Elapsed.TotalSeconds} s" : $"{(int)clock.Elapsed.TotalMinutes} min")}");
        return exit is { } done ? OwnCommands.Outcome(order, done) : new($"Zeitüberschreitung nach {order.TimeoutMinutes} Minuten. Vermutlich wartet das Programm unsichtbar auf eine Eingabe.");
    }
}

/// <summary>Was für ein eigenes Paket wirklich startet und was der Exit-Code bedeutet.</summary>
internal static class OwnCommands
{
    private static string Msiexec => Path.Combine(Environment.SystemDirectory, "msiexec.exe");
    private const string Quiet = "/qn /norestart";

    /// <param name="same">Genau dieses MSI ist schon installiert. Windows Installer fasst es sonst nicht noch einmal an.</param>
    public static (string File, string Arguments) Install(OwnPackageOrder order, string folder, bool same)
    {
        var (setup, args) = (Path.Combine(folder, order.Files[0].Name), Fill(order.Arguments, folder));
        if (order.Kind != "msi") return (setup, args);
        var again = same && !args.Contains("REINSTALL", StringComparison.OrdinalIgnoreCase) ? " REINSTALL=ALL REINSTALLMODE=vomus" : "";
        return (Msiexec, $"/i \"{setup}\" {args}{again}".TrimEnd());
    }

    /// <param name="own">Befehl aus dem Eintrag des Programms.</param>
    /// <returns>null = der Weg, den das Programm selbst nennt.</returns>
    public static (string File, string Arguments)? Uninstall(OwnPackageOrder order, SoftwareDto? program, string folder, (string File, string Arguments)? own)
    {
        var args = order.Arguments is null ? null : Fill(order.Arguments, folder);
        var product = program is null ? order.Kind == "msi" ? order.ProductCode : null : program.Source.StartsWith("msi", StringComparison.Ordinal) && program.Id.Split('|', 2) is [_, var sub] && Guid.TryParse(sub, out _) ? sub : null;
        // Die Schalter des Pakets gelten für sein eigenes Setup. Hat das ein MSI ausgepackt, versteht Windows Installer sie nicht.
        if (product is not null) return (Msiexec, $"/x {product} {(order.Kind == "msi" && !string.IsNullOrWhiteSpace(args) ? args : Quiet)}");
        if (string.IsNullOrWhiteSpace(args)) return null;
        if (order.Files.Count > 0) return order.Kind == "msi" ? (Msiexec, $"/x \"{Path.Combine(folder, order.Files[0].Name)}\" {args}") : (Path.Combine(folder, order.Files[0].Name), args);
        if (own is not var (file, known)) return null;
        // „/uninstall“ steht oft schon im Eintrag.
        var given = args.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rest = known.Contains('"') ? known : string.Join(' ', known.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(a => !given.Contains(a)));
        // Nach hinten: „_?=Ordner“ muss bei NSIS das Letzte bleiben.
        return (file, rest.StartsWith("_?=", StringComparison.Ordinal) ? $"{args} {rest}" : $"{rest} {args}".Trim());
    }

    /// <summary>Setzt den Ordner ein, in dem das Paket am Gerät liegt.</summary>
    internal static string Fill(string? arguments, string folder) => (arguments ?? "").Replace(OwnPackaging.Folder, folder, StringComparison.OrdinalIgnoreCase).Trim();

    /// <summary>Lässt das Setup ein Protokoll schreiben, wenn seine Art das kann und der Admin es nicht selbst angegeben hat.</summary>
    internal static string WithLog(string kind, string file, string arguments, string log)
    {
        if (InstallerLog.Logs().IsMatch(arguments)) return arguments;
        if (Path.GetFileName(file.Replace('\\', '/')).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) return $"{arguments} /l*v \"{log}\"";
        return kind switch { "inno" => $"{arguments} /LOG=\"{log}\"", "burn" => $"{arguments} /log \"{log}\"", _ => arguments };
    }

    /// <summary>Hat eine Installation nichts verändert? Nur dann, wenn auch eine andere Version zu erwarten war.</summary>
    internal static bool Unchanged(OwnPackageOrder order, SoftwareDto? before, SoftwareDto after)
        => before is not null && before.Id == after.Id && ProgramMatch.VersionOf(before) is { } old && ProgramVersion.Same(old, ProgramMatch.VersionOf(after)) && !ProgramVersion.Same(old, order.Shown ?? order.Version);

    internal static InstallJobs.OwnOutcome Outcome(OwnPackageOrder order, int code)
    {
        const string Restart = "Zum Abschluss ist ein Neustart nötig.";
        if (order.Codes.FirstOrDefault(c => c.Code == code) is { } known)
            return known.Means switch
            {
                OwnExitCode.Fine => new(null, code == 0 ? 0 : code),
                OwnExitCode.Reboot => new(null, code, true, Restart),
                _ => new($"Code {code} bedeutet laut Paket: {known.Text ?? "fehlgeschlagen"}.", code),
            };
        return code switch { 0 => new(null, 0), 3010 or 1641 => new(null, code, true, Restart), _ => new($"Das Installationsprogramm meldet einen Fehler (Code {InstallCauses.Show(code)}).", code) };
    }
}
