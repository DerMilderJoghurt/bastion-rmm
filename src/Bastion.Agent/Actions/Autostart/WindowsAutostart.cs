using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>
/// Windows: die Run-Schlüssel und Autostart-Ordner für alle und je Benutzer, dazu die Aufgabenplanung. Aus- und Einschalten geht wie im
/// Taskmanager über „StartupApproved“, der Eintrag selbst bleibt unverändert.
/// </summary>
internal static class WindowsAutostart
{
    private const string Current = @"Software\Microsoft\Windows\CurrentVersion", Approved = @"Explorer\StartupApproved";

    public static async Task<List<AutostartItem>> ReadAsync(List<string> notes)
    {
        if (!OperatingSystem.IsWindows()) return [];
        var items = new List<AutostartItem>();
        await AutostartActions.PartAsync("Autostart für alle Benutzer", notes, () => { if (OperatingSystem.IsWindows()) Machine(items); return Task.CompletedTask; });
        foreach (var user in UserHives.List().Where(u => u.Sid != UserHives.System))
            await AutostartActions.PartAsync($"Autostart von {user.Name}", notes, () => { if (OperatingSystem.IsWindows()) Person(items, user); return Task.CompletedTask; });
        await AutostartActions.PartAsync("Aufgabenplanung", notes, () => TasksAsync(items));
        return items;
    }

    // ---- Autostart ----
    [SupportedOSPlatform("windows")]
    private static void Machine(List<AutostartItem> items)
    {
        foreach (var (view, approved, node) in new[] { (RegistryView.Registry64, "Run", ""), (RegistryView.Registry32, "Run32", @"WOW6432Node\") })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = hklm.OpenSubKey(Current);
            if (key is not null) Values(items, key, view, approved, $@"HKLM\Software\{node}Microsoft\Windows\CurrentVersion", null, WriteMachine);
            // Auf 32-Bit-Windows zeigen beide Sichten dasselbe.
            if (!Environment.Is64BitOperatingSystem) break;
        }
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var folder = root.OpenSubKey($@"{Current}\{Approved}\StartupFolder");
        Folder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), folder, null, null, WriteMachine);
    }

    /// <summary>„StartupApproved“ steht für beide Sichten im 64-Bit-Zweig, nur die Einträge selbst sind getrennt.</summary>
    [SupportedOSPlatform("windows")]
    private static void WriteMachine(Action<RegistryKey> write, RegistryView view = RegistryView.Registry64)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using var key = hklm.OpenSubKey(Current, writable: true) ?? throw new InvalidOperationException("Der Schlüssel fehlt in der Registrierung.");
        write(key);
    }

    [SupportedOSPlatform("windows")]
    private static void Person(List<AutostartItem> items, RegistryUserDto user)
    {
        void Write(Action<RegistryKey> write, RegistryView view) => UserHives.Use(user.Sid, Current, writable: true, key =>
        {
            write(key ?? throw new InvalidOperationException("Der Schlüssel fehlt in der Registrierung."));
            return true;
        });
        var home = UserHives.Profiles().FirstOrDefault(p => p.Sid.Equals(user.Sid, StringComparison.OrdinalIgnoreCase)).Directory;
        UserHives.Use(user.Sid, Current, writable: false, key =>
        {
            if (key is not null) Values(items, key, RegistryView.Registry64, "Run", @"HKCU\Software\Microsoft\Windows\CurrentVersion", user, Write);
            using var folder = key?.OpenSubKey($@"{Approved}\StartupFolder");
            if (home is not null) Folder(items, Path.Combine(home, @"AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"), folder, user, null, Write);
            return true;
        });
    }

    [SupportedOSPlatform("windows")]
    private static void Values(List<AutostartItem> items, RegistryKey current, RegistryView view, string approvedName, string location, RegistryUserDto? user, Action<Action<RegistryKey>, RegistryView> write)
    {
        RegistryKey? approved = null;
        if (user is null)
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            approved = hklm.OpenSubKey($@"{Current}\{Approved}\{approvedName}");
        }
        else approved = current.OpenSubKey($@"{Approved}\{approvedName}");
        using (approved)
            foreach (var (sub, type) in new[] { ("Run", "run"), ("RunOnce", "runonce"), (@"Policies\Explorer\Run", "policy") })
            {
                using var key = current.OpenSubKey(sub);
                foreach (var name in key?.GetValueNames() ?? [])
                {
                    if (name.Length == 0 || CleanText.Of(key!.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString()) is not { Length: > 0 } command) continue;
                    var entry = new AutostartEntryDto($"{type}|{user?.Sid}|{location}|{name}", false, type, AutostartActions.Clip(name, 200),
                        type != "run" || IsOn(approved?.GetValue(name) as byte[]), AutostartActions.Text(command), user?.Name, $@"{location}\{sub}",
                        Schedule: type == "runonce" ? "Einmal bei der nächsten Anmeldung" : "Bei der Anmeldung",
                        Note: type switch { "runonce" => "Läuft nur einmal und verschwindet danach von selbst.", "policy" => "Kommt aus einer Gruppenrichtlinie und lässt sich nur dort ändern.", _ => null });
                    items.Add(new(entry, type != "run" ? null : on => { write(k => Approve(k, approvedName, name, on), RegistryView.Registry64); return Task.CompletedTask; },
                        Delete: type == "policy" ? null : () =>
                        {
                            write(k =>
                            {
                                using (var list = k.OpenSubKey(sub, writable: true)) list?.DeleteValue(name, throwOnMissingValue: false);
                                Forget(k, approvedName, name);
                            }, view);
                            return Task.CompletedTask;
                        }));
                }
            }
    }

    [SupportedOSPlatform("windows")]
    private static void Folder(List<AutostartItem> items, string path, RegistryKey? approved, RegistryUserDto? user, string? note, Action<Action<RegistryKey>, RegistryView> write)
    {
        if (path.Length == 0 || !Directory.Exists(path)) return;
        foreach (var file in new DirectoryInfo(path).EnumerateFiles().Where(f => !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            items.Add(new(new AutostartEntryDto($"folder|{user?.Sid}|{file.Name}", false, "folder", AutostartActions.Clip(Path.GetFileNameWithoutExtension(file.Name), 200),
                IsOn(approved?.GetValue(file.Name) as byte[]), AutostartActions.Text(file.FullName), user?.Name, AutostartActions.Text(path), "Bei der Anmeldung", Note: note),
                on => { write(k => Approve(k, "StartupFolder", file.Name, on), RegistryView.Registry64); return Task.CompletedTask; },
                Delete: () =>
                {
                    // Den Ordner eines Benutzers kann er selbst umleiten. Als SYSTEM würde Bastion sonst woanders löschen.
                    for (var dir = file.Directory; user is not null && dir?.Parent is not null; dir = dir.Parent)
                        if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidOperationException($"{dir.FullName} ist umgeleitet, Bastion löscht dort nichts.");
                    file.Delete();
                    write(k => Forget(k, "StartupFolder", file.Name), RegistryView.Registry64);
                    return Task.CompletedTask;
                }));
    }

    /// <summary>Erstes Byte ungerade = ausgeschaltet. Ohne Eintrag gilt der Autostart als eingeschaltet.</summary>
    internal static bool IsOn(byte[]? approved) => approved is not { Length: > 0 } || (approved[0] & 1) == 0;

    /// <summary>So schreibt es auch der Taskmanager: 2 = ein, 3 = aus mit dem Zeitpunkt dahinter.</summary>
    internal static byte[] ApprovedValue(bool on, DateTimeOffset now)
    {
        var value = new byte[12];
        value[0] = on ? (byte)2 : (byte)3;
        if (!on) BitConverter.TryWriteBytes(value.AsSpan(4), now.ToFileTime());
        return value;
    }

    [SupportedOSPlatform("windows")]
    private static void Approve(RegistryKey current, string list, string name, bool on)
    {
        using var key = current.CreateSubKey($@"{Approved}\{list}", writable: true);
        key.SetValue(name, ApprovedValue(on, DateTimeOffset.UtcNow), RegistryValueKind.Binary);
    }

    [SupportedOSPlatform("windows")]
    private static void Forget(RegistryKey current, string list, string name)
    {
        using var key = current.OpenSubKey($@"{Approved}\{list}", writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    // ---- Aufgabenplanung ----
    /// <summary>Über das COM-Objekt in einem Rutsch. Get-ScheduledTask bräuchte für jede Aufgabe eine eigene Abfrage.</summary>
    private const string ListScript = """
        $s = New-Object -ComObject Schedule.Service; $s.Connect()
        $out = New-Object Collections.Generic.List[object]
        $todo = New-Object Collections.Generic.Stack[object]; $todo.Push($s.GetFolder('\'))
        while ($todo.Count) {
          $f = $todo.Pop()
          try { foreach ($c in $f.GetFolders(0)) { $todo.Push($c) } } catch { }
          try { $tasks = $f.GetTasks(1) } catch { continue }
          foreach ($t in $tasks) {
            try {
              $out.Add(@{ p = $t.Path; e = [bool]$t.Enabled; s = [int]$t.State; r = [int]$t.LastTaskResult; x = [string]$t.Xml
                l = $t.LastRunTime.ToUniversalTime().ToString('o'); n = $t.NextRunTime.ToUniversalTime().ToString('o') })
            } catch { }
          }
        }
        ConvertTo-Json -Compress -InputObject $out.ToArray()
        """;

    private const string FindScript = """
        $s = New-Object -ComObject Schedule.Service; $s.Connect()
        $p = $env:BASTION_ARG_PATH; $i = $p.LastIndexOf('\'); $dir = if ($i -le 0) { '\' } else { $p.Substring(0, $i) }
        $f = $s.GetFolder($dir); $n = $p.Substring($i + 1); $t = $f.GetTask($n)

        """;

    /// <summary>
    /// flags 2 = nur neu anlegen, 4 = nur ändern. Die Art der Anmeldung steht in der Beschreibung; ohne Kennwort geht alles außer
    /// Aufgaben mit gespeichertem Kennwort.
    /// </summary>
    private const string CreateScript = """
        $s = New-Object -ComObject Schedule.Service; $s.Connect()
        [void]$s.GetFolder('\').RegisterTask($env:BASTION_ARG_NAME, $env:BASTION_ARG_XML, 2, $null, $null, [int]$env:BASTION_ARG_LOGON)
        """;

    internal sealed record RawTask(string P, bool E, int S, int R, string X, string L, string N);

    private static async Task TasksAsync(List<AutostartItem> items)
    {
        var result = await PowerShellRunner.RunAsync(ListScript, timeout: TimeSpan.FromSeconds(35));
        if (result.ExitCode != 0) throw new InvalidOperationException(result.Error.Length > 0 ? result.Error : $"PowerShell meldet Fehler {result.ExitCode}.");
        foreach (var raw in Tasks(result.Output))
            items.Add(new(raw, on => Script($"$t.Enabled = [bool]({(on ? 1 : 0)})", raw.Id), raw.Enabled ? () => Script("[void]$t.Run($null)", raw.Id) : null,
                () => Script("$f.DeleteTask($n, 0)", raw.Id),
                async () => TaskXml.ToPlan(await Script("$t.Xml", raw.Id), raw.Name) is var plan && plan.User == TaskUsers.Keep ? plan with { UserText = Account(plan.UserText) } : plan,
                async plan =>
                {
                    var (xml, logon) = TaskXml.Change(await Script("$t.Xml", raw.Id), plan with { User = Sid(plan.User) });
                    await Script("[void]$f.RegisterTask($n, $env:BASTION_ARG_XML, 4, $null, $null, [int]$env:BASTION_ARG_LOGON)", raw.Id, xml, logon);
                }));

        static Task<string> Script(string action, string id, string xml = "", int logon = 0)
            => RunAsync(FindScript + action, new() { ["path"] = id["task|".Length..], ["xml"] = xml, ["logon"] = logon.ToString(CultureInfo.InvariantCulture) });
    }

    private static async Task<string> RunAsync(string script, Dictionary<string, string> args)
    {
        var r = await PowerShellRunner.RunAsync(script, args, TimeSpan.FromSeconds(20));
        return r.ExitCode == 0 ? r.Output : throw new InvalidOperationException(r.Error.Length > 0 ? r.Error : $"PowerShell meldet Fehler {r.ExitCode}.");
    }

    public static async Task CreateAsync(TaskPlanDto plan)
    {
        var (xml, logon) = TaskXml.Create(plan with { User = Sid(plan.User) });
        await RunAsync(CreateScript, new() { ["name"] = plan.Name, ["xml"] = xml, ["logon"] = logon.ToString(CultureInfo.InvariantCulture) });
    }

    /// <summary>Kennung eines eingetippten Benutzers. „system“, „users“ und „keep“ bleiben, wie sie sind.</summary>
    private static string Sid(string user)
    {
        if (user is TaskUsers.System or TaskUsers.SignedIn or TaskUsers.Keep || !OperatingSystem.IsWindows()) return user;
        try { return ((System.Security.Principal.SecurityIdentifier)new System.Security.Principal.NTAccount(user).Translate(typeof(System.Security.Principal.SecurityIdentifier))).Value; }
        catch (System.Security.Principal.IdentityNotMappedException) { throw new InvalidOperationException($"Den Benutzer „{user}“ kennt das Gerät nicht."); }
    }

    internal static List<AutostartEntryDto> Tasks(string json)
        => json.Length == 0 ? [] : (JsonSerializer.Deserialize<List<RawTask>>(json, JsonSerializerOptions.Web) ?? []).Select(t =>
        {
            var info = TaskXml.Parse(t.X);
            var last = Time(t.L);
            var (text, failed) = last is null ? (null, false) : Outcome(t.R);
            var cut = t.P.LastIndexOf('\\');
            return new AutostartEntryDto("task|" + t.P, true, "task", AutostartActions.Clip(t.P[(cut + 1)..], 200), t.E, info.Command, Account(info.User),
                cut <= 0 ? @"\" : AutostartActions.Clip(t.P[..cut]), info.Schedule ?? "Nur von Hand oder durch ein Programm", t.E ? Time(t.N) : null, last, text, failed, t.S == 4,
                t.P.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase), Note: t.E ? null : "Ausgeschaltete Aufgaben lassen sich nicht starten.", Description: info.Description);
        }).ToList();

    /// <summary>Für „nie“ liefert Windows ein Datum von 1899 oder 1999.</summary>
    private static DateTimeOffset? Time(string text)
        => DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) && at.Year > 2000 ? at.ToUniversalTime() : null;

    internal static (string? Text, bool Failed) Outcome(int code) => unchecked((uint)code) switch
    {
        0 => ("Erfolgreich", false),
        0x00041301 => ("Läuft gerade", false),
        0x00041303 => ("Noch nie gelaufen", false),
        0x00041306 => ("Von einem Benutzer beendet", false),
        0x00041325 => ("Wartet auf den Start", false),
        0x800710E0 => ("Vom Benutzer oder Administrator abgelehnt (0x800710E0)", true),
        0x80070002 => ("Datei nicht gefunden (0x80070002)", true),
        0x80070005 => ("Zugriff verweigert (0x80070005)", true),
        0xC000013A => ("Abgebrochen (0xC000013A)", true),
        var other => ($"Fehler 0x{other:X}", true),
    };

    private static string? Account(string? user) => user switch
    {
        "S-1-5-18" => "SYSTEM", "S-1-5-19" => "Lokaler Dienst", "S-1-5-20" => "Netzwerkdienst", "S-1-5-32-544" => "Administratoren", "S-1-5-32-545" => "Benutzer", "S-1-5-4" => "Interaktiv", "S-1-5-11" => "Angemeldete Benutzer", "S-1-1-0" => "Jeder",
        not null when user.StartsWith("S-1-", StringComparison.Ordinal) && OperatingSystem.IsWindows() => UserHives.AccountName(user),
        _ => user,
    };
}
