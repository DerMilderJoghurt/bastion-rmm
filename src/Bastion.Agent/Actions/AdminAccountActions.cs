using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Das verwaltete Admin-Konto (ab 0.74.0). „check“ sagt, ob ein Wechsel möglich ist, „set“ setzt genau das Kennwort, das der Server schickt.
/// Dasselbe Kennwort noch einmal zu setzen schadet nicht, der Server darf einen abgebrochenen Wechsel also wiederholen.
/// </summary>
public sealed class AdminAccountActions(IOptions<AgentOptions> options, AdminAccountKeeper keeper, TimeProvider time, ILogger<AdminAccountActions> logger)
{
    private string StampFile => Path.Combine(options.Value.DataDirectory, "admin-account.json");
    private sealed record Stamp(string Account, string Id);

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        string op = args.GetValueOrDefault("op", ""), account = args.GetValueOrDefault("account", "");
        var own = args.GetValueOrDefault("existing") != "1";
        if (op is not ("check" or "set" or "rename" or "open")) return new AgentActionResult(false, "Unbekannte Aktion.");
        if (Invalid(account, own, OperatingSystem.IsWindows()) is { } invalid) return Reply(new(AdminAccountStates.Failed, Message: invalid));
        await keeper.Gate.WaitAsync();
        try
        {
            var state = await CheckAsync(account, own);
            if (state.State != AdminAccountStates.Ok) return Reply(state);
            return Reply(own ? await OwnAsync(op, account, state, args) : op == "set" ? await SetAsync(account, false, state, args) : state);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or TimeoutException) { return Reply(new(AdminAccountStates.Failed, Message: Redact(ex.Message, args.GetValueOrDefault("password"), args.GetValueOrDefault("old")))); }
        finally { keeper.Gate.Release(); }
    }

    /// <summary>Das eigene Konto. Unter welchem Namen es gerade läuft, entscheidet die Kennung, nicht der Name.</summary>
    private async Task<AdminAccountReply> OwnAsync(string op, string wanted, AdminAccountReply state, IReadOnlyDictionary<string, string> args)
    {
        var known = keeper.Load();
        var id = known?.Identity ?? args.GetValueOrDefault("identity");
        if (string.IsNullOrEmpty(id)) id = null;
        async Task<(OwnAccount.Local? Mine, bool Foreign)> Find() => OwnAccount.Pick(await OwnAccount.FindAsync([wanted, AdminAccountStates.OwnAccount], id), wanted, id, known?.Account ?? args.GetValueOrDefault("known"), OperatingSystem.IsWindows());

        var (mine, foreign) = await Find();
        if (mine is null && foreign) return state with { State = AdminAccountStates.Failed, Message = $"Am Gerät gibt es schon ein anderes Konto „{wanted}“. Bastion übernimmt es nicht. Wähle einen anderen Namen für das Admin-Konto." };
        string? note = null;
        var actual = mine?.Name ?? wanted;
        if (mine is not null && !mine.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase))
        {
            if (foreign) note = $"Am Gerät gibt es schon ein anderes Konto „{wanted}“. Das Admin-Konto heißt deshalb weiter „{actual}“.";
            else if (OperatingSystem.IsMacOS()) note = $"{OwnAccount.NoRename} Es heißt weiter „{actual}“.";
            else if (op == "rename")
            {
                if (await OwnAccount.RenameAsync(mine, wanted) is { } problem) note = $"Das Admin-Konto ließ sich nicht umbenennen und heißt weiter „{actual}“: {problem}";
                else
                {
                    logger.LogInformation("Admin-Konto {Old} heißt jetzt {New}", actual, wanted);
                    if (Load() is { } stamp && stamp.Account.Equals(actual, StringComparison.OrdinalIgnoreCase)) Save(stamp with { Account = wanted });
                    (mine, actual) = (mine with { Name = wanted }, wanted);
                    // Der Eintrag zum Ausblenden hängt am Namen.
                    if (known is not null) { keeper.Save(known = known with { Account = wanted }); await keeper.ApplyAsync(fresh: true); }
                }
            }
            else if (op == "check") return state with { State = AdminAccountStates.Rename, Account = actual, Identity = mine.Id, LoggedOn = OwnAccount.LoggedOn(actual), Stamp = StampOf(actual) };
        }

        var reply = state with { LoggedOn = OwnAccount.LoggedOn(actual), Stamp = StampOf(actual) };
        if (op == "set")
        {
            reply = await SetAsync(actual, true, reply, args);
            // Erst jetzt gibt es ein neues Konto und damit seine Kennung.
            if (mine is null && reply.Changed) mine = (await OwnAccount.FindAsync([actual], null)).FirstOrDefault(l => l.Name.Equals(actual, StringComparison.OrdinalIgnoreCase));
        }
        if (mine is not null && args.ContainsKey("offline"))
        {
            int Minutes(string key, int max) => int.TryParse(args.GetValueOrDefault(key), out var n) ? Math.Clamp(n, 0, max) : 0;
            var next = (known ?? new OwnAccountState(actual, mine.Id)) with { Account = actual, Identity = mine.Id, Hide = args.GetValueOrDefault("hide") == "1", OnDemand = args.GetValueOrDefault("demand") == "1", OfflineMinutes = Minutes("offline", 7 * 24 * 60) };
            // Als Dauer, nicht als Uhrzeit: Die Uhr am Gerät muss nicht stimmen.
            if (Minutes("open", 24 * 60) is > 0 and var open) next = next with { OpenUntil = time.GetUtcNow().AddMinutes(open) };
            if (next != known) keeper.Save(next);
            reply = reply with { Access = await keeper.ApplyAsync(fresh: op == "set") };
        }
        return reply with { Account = actual, Identity = mine?.Id, Message = reply.Message ?? note };
    }

    private async Task<AdminAccountReply> SetAsync(string account, bool own, AdminAccountReply state, IReadOnlyDictionary<string, string> args)
    {
        string password = args.GetValueOrDefault("password", ""), id = args.GetValueOrDefault("id", "");
        if (password.Length is < 12 or > LocalUserActions.MaxPassword || password.Any(c => c is < '!' or > '~') || !Guid.TryParse(id, out _)) return state with { State = AdminAccountStates.Failed, Message = "Ungültiges Kennwort." };
        var (changed, error) = OperatingSystem.IsWindows() ? await WindowsAsync(account, own, password)
            : OperatingSystem.IsMacOS() ? await MacAsync(account, password, args.GetValueOrDefault("old")) : await LinuxAsync(account, password);
        error = Redact(error, password, args.GetValueOrDefault("old"));
        if (changed) Save(new(account, id));
        // Der Grund geht nur an Bastion und steht dort am Gerät. Im Log hat nichts zu stehen, was mit einem Kennwort in Berührung kam.
        if (error is null) logger.LogInformation("Kennwort des Admin-Kontos gewechselt");
        else logger.LogWarning("Kennwort des Admin-Kontos nicht gewechselt, der Grund steht in Bastion am Gerät");
        return state with { State = error is null ? AdminAccountStates.Ok : AdminAccountStates.Failed, Changed = changed, Stamp = changed ? id : state.Stamp, Message = error };
    }

    /// <summary>
    /// Entfernt Kennwörter aus einer Fehlermeldung. PowerShell zitiert manchmal die Zeile, an der etwas schiefging, und bricht sie dabei um,
    /// sysadminctl bekommt das vorläufige Kennwort als Parameter.
    /// </summary>
    internal static string? Redact(string? text, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(text)) return text;
        foreach (var secret in secrets.Where(s => s is { Length: > 3 }).OrderByDescending(s => s!.Length)) text = text.Replace(secret!, "•••", StringComparison.OrdinalIgnoreCase);
        // Umgebrochen oder abgeschnitten steht nur ein Stück davon da.
        const int Part = 6;
        var plain = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        return secrets.Any(s => s is { Length: >= Part } && Enumerable.Range(0, s.Length - Part + 1).Any(i => plain.Contains(s.Substring(i, Part), StringComparison.OrdinalIgnoreCase))) ? "Das System hat einen Fehler gemeldet. Die Meldung enthielt das Kennwort und wurde deshalb verworfen." : text;
    }

    private string? StampOf(string account) => Load() is { } stamp && stamp.Account.Equals(account, StringComparison.OrdinalIgnoreCase) ? stamp.Id : null;

    private static AgentActionResult Reply(AdminAccountReply reply) => new(true, "", JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));

    internal static string? Invalid(string account, bool own, bool windows)
        => own ? AdminAccountStates.IsOwnName(account) && (windows || account == account.ToLowerInvariant()) ? null : "Dieser Name geht für das Admin-Konto nicht."
            : !windows ? "Ein vorhandenes Konto geht nur unter Windows."
            : LocalUserActions.IsWindowsName(account) ? null : "Ungültiger Benutzername.";

    /// <summary>Läuft vor jedem Wechsel noch einmal, nicht nur in der Oberfläche: Ein Gerät kann inzwischen Domänencontroller sein.</summary>
    private async Task<AdminAccountReply> CheckAsync(string account, bool own)
    {
        if (OperatingSystem.IsWindows())
        {
            if (LocalUserActions.IsDomainController()) return new(AdminAccountStates.DomainController);
            if (LapsActive()) return new(AdminAccountStates.Laps);
            if (!own && await WindowsUseAsync(account) is { } blocked) return blocked;
        }
        return new(AdminAccountStates.Ok, LoggedOn: OwnAccount.LoggedOn(account), Stamp: StampOf(account));
    }

    private Stamp? Load()
    {
        try { return File.Exists(StampFile) ? JsonSerializer.Deserialize<Stamp>(File.ReadAllText(StampFile)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void Save(Stamp stamp)
    {
        try { File.WriteAllText(StampFile, JsonSerializer.Serialize(stamp)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Stand des Admin-Kontos nicht gespeichert"); }
    }

    // ---- Windows ----
    /// <summary>
    /// Verwaltet LAPS hier ein Kennwort? Windows LAPS steckt in jedem aktuellen Windows, zählt also nur, wenn BackupDirectory auf 1 (Entra ID) oder
    /// 2 (Active Directory) steht. Wie bei Windows selbst gilt die erste Stelle, an der überhaupt etwas eingestellt ist.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static bool LapsActive()
    {
        foreach (var path in new[] { @"Software\Microsoft\Policies\LAPS", @"Software\Microsoft\Windows\CurrentVersion\Policies\LAPS", @"Software\Microsoft\Windows\CurrentVersion\LAPS\Config" })
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key is { ValueCount: > 0 }) return key.GetValue("BackupDirectory") is 1 or 2;
        }
        using var old = Registry.LocalMachine.OpenSubKey(@"Software\Policies\Microsoft Services\AdmPwd");
        return old?.GetValue("AdmPwdEnabled") is 1;
    }

    /// <summary>Wer das Kennwort eines fremden Kontos wechselt, legt alles lahm, was es gespeichert hat. Solche Konten lässt Bastion in Ruhe.</summary>
    private const string WindowsUse = """
        $name = $env:BASTION_ARG_NAME
        $user = Get-LocalUser -Name $name -ErrorAction SilentlyContinue
        if (-not $user) { 'missing'; return }
        $self = @($name, ".\$name", "$env:COMPUTERNAME\$name", $user.SID.Value)
        Get-CimInstance Win32_Service | Where-Object { $self -contains $_.StartName } | ForEach-Object { "Dienst $($_.DisplayName)" }
        Get-ScheduledTask | Where-Object { $_.Principal.LogonType -eq 'Password' -and $self -contains $_.Principal.UserId } | ForEach-Object { "Aufgabe $($_.TaskName)" }
        $logon = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
        if ($logon.AutoAdminLogon -eq '1' -and $self -contains $logon.DefaultUserName) { 'die automatische Anmeldung' }
        """;

    private static async Task<AdminAccountReply?> WindowsUseAsync(string account)
    {
        var r = await PowerShellRunner.RunAsync(WindowsUse, new Dictionary<string, string> { ["name"] = account }, TimeSpan.FromSeconds(35));
        if (r.ExitCode != 0) return new(AdminAccountStates.Failed, Message: r.Error.Length > 0 ? r.Error : "Das Konto ließ sich nicht prüfen.");
        var lines = r.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines is ["missing"] ? new(AdminAccountStates.Missing) : lines.Length > 0 ? new(AdminAccountStates.InUse, Message: string.Join(", ", lines.Take(5)) + (lines.Length > 5 ? " …" : "")) : null;
    }

    private const string WindowsSet = LocalUserActions.NeedsPassword + """
        $name = $env:BASTION_ARG_NAME
        $pw = ConvertTo-SecureString $env:BASTION_ARG_PASSWORD -AsPlainText -Force
        $user = Get-LocalUser -Name $name -ErrorAction SilentlyContinue
        if ($user) { Set-LocalUser -Name $name -Password $pw }
        elseif ($env:BASTION_ARG_OWN -eq '1') { New-LocalUser -Name $name -Password $pw -FullName 'Bastion Admin' -Description $env:BASTION_ARG_MARKER | Out-Null }
        else { throw 'Das Konto gibt es nicht.' }
        'set'
        if ($env:BASTION_ARG_OWN -eq '1') {
            Set-LocalUser -Name $name -PasswordNeverExpires $true
            Enable-LocalUser -Name $name
            $sid = (Get-LocalUser -Name $name).SID.Value
            $group = Get-LocalGroup -SID 'S-1-5-32-544'
            try { Add-LocalGroupMember -Group $group -Member $name }
            catch { if ($_.FullyQualifiedErrorId -notlike 'MemberExists*') { throw } }
        }
        try { Set-NeedsPassword $name } catch { throw "Das Kennwort ist gesetzt, Windows erlaubt dem Konto aber weiter ein leeres: $($_.Exception.Message)" }
        """;

    private static async Task<(bool Changed, string? Error)> WindowsAsync(string account, bool own, string password)
    {
        var r = await PowerShellRunner.RunAsync(WindowsSet, new Dictionary<string, string> { ["name"] = account, ["password"] = password, ["own"] = own ? "1" : "0", ["marker"] = OwnAccount.Marker }, TimeSpan.FromSeconds(35));
        var error = r.ExitCode == 0 ? null : r.Error.Length > 0 ? r.Error : "Windows hat einen Fehler gemeldet.";
        return (r.Output.Split('\n').Any(l => l.Trim() == "set"), error);
    }

    // ---- Linux ----
    /// <summary>Ein eigenes Konto mit sudo, nie root.</summary>
    private static async Task<(bool, string?)> LinuxAsync(string account, string password)
    {
        var groups = File.ReadLines("/etc/group").Select(l => l.Split(':')[0]).ToHashSet(StringComparer.Ordinal);
        if (new[] { "sudo", "wheel" }.FirstOrDefault(groups.Contains) is not { } group) return (false, "Es gibt weder die Gruppe sudo noch wheel.");
        if (File.ReadLines("/etc/passwd").Select(l => l.Split(':')).FirstOrDefault(f => f[0] == account) is { Length: > 2 } entry)
        {
            if (entry[2] == "0") return (false, "Das Konto hat die Kennung von root, das fasst Bastion nicht an.");
        }
        else if (await OwnAccount.StepAsync("useradd", ["-m", "-s", "/bin/bash", "-c", "Bastion Admin", "--", account]) is { } create) return (false, create);
        if (await OwnAccount.StepAsync("chpasswd", [], $"{account}:{password}\n") is { } set) return (false, set);
        return (true, await OwnAccount.StepAsync("usermod", ["-aG", group, "--", account]) ?? await OwnAccount.StepAsync("chage", ["-M", "-1", "-E", "-1", "--", account]));
    }

    // ---- Mac ----
    /// <summary>
    /// Kennwörter gehen über die Eingabe von dscl, nicht als Parameter, sonst stünden sie in der Prozessliste. Hat das Konto ein Secure Token,
    /// verlangt macOS das bisherige Kennwort.
    /// </summary>
    private static async Task<(bool, string?)> MacAsync(string account, string password, string? old)
    {
        var path = "/Users/" + account;
        if (await OwnAccount.StepAsync("/usr/bin/dscl", [".", "-read", path, "UniqueID"]) is not null)
        {
            old = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789", 32);
            if (await OwnAccount.StepAsync("/usr/sbin/sysadminctl", ["-addUser", account, "-fullName", "Bastion Admin", "-password", old, "-admin"]) is { } create) return (false, Redact(create, old));
        }
        var error = old is { Length: > 0 } ? await MacPasswordAsync($"passwd {path} {old} {password}\n") : null;
        if (old is not { Length: > 0 } || error is not null) error = await MacPasswordAsync($"passwd {path} {password}\n");
        return error is not null ? (false, error) : (true, await OwnAccount.StepAsync("/usr/sbin/dseditgroup", ["-o", "edit", "-a", account, "-t", "user", "admin"]));
    }

    private static async Task<string?> MacPasswordAsync(string command)
    {
        var (code, output) = await OwnAccount.ExecAsync("/usr/bin/dscl", ["."], command);
        return code == 0 && !output.Contains("Error", StringComparison.OrdinalIgnoreCase) ? null : "macOS hat das Kennwort nicht angenommen: " + MacError(output);
    }

    /// <summary>Aus der Ausgabe von dscl nur die Fehler, ohne die Eingabe, in der das Kennwort stehen könnte.</summary>
    internal static string MacError(string output)
        => Regex.Match(output, @"eDS\w+|DS Error: -?\d+") is { Success: true } m ? m.Value : "Verzeichnisdienst meldet einen Fehler";
}
