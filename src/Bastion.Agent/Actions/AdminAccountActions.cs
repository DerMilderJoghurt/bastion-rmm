using System.Diagnostics;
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
public sealed class AdminAccountActions(IOptions<AgentOptions> options, ILogger<AdminAccountActions> logger)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private string StampFile => Path.Combine(options.Value.DataDirectory, "admin-account.json");
    private sealed record Stamp(string Account, string Id);

    public async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        string op = args.GetValueOrDefault("op", ""), account = args.GetValueOrDefault("account", "");
        var own = args.GetValueOrDefault("existing") != "1";
        if (op is not ("check" or "set")) return new AgentActionResult(false, "Unbekannte Aktion.");
        if (Invalid(account, own, OperatingSystem.IsWindows()) is { } invalid) return Reply(new(AdminAccountStates.Failed, Message: invalid));
        await Gate.WaitAsync();
        try
        {
            var state = await CheckAsync(account, own);
            if (op == "check" || state.State != AdminAccountStates.Ok) return Reply(state);
            string password = args.GetValueOrDefault("password", ""), id = args.GetValueOrDefault("id", "");
            if (password.Length is < 12 or > LocalUserActions.MaxPassword || password.Any(c => c is < '!' or > '~') || !Guid.TryParse(id, out _)) return new AgentActionResult(false, "Ungültiges Kennwort.");
            var (changed, error) = OperatingSystem.IsWindows() ? await WindowsAsync(account, own, password)
                : OperatingSystem.IsMacOS() ? await MacAsync(account, password, args.GetValueOrDefault("old")) : await LinuxAsync(account, password);
            if (changed) Save(new(account, id));
            logger.Log(error is null ? LogLevel.Information : LogLevel.Warning, "Kennwort von {Account}: {Result}", account, error ?? "gewechselt");
            return Reply(new(error is null ? AdminAccountStates.Ok : AdminAccountStates.Failed, changed, state.LoggedOn, changed ? id : state.Stamp, error));
        }
        finally { Gate.Release(); }
    }

    private static AgentActionResult Reply(AdminAccountReply reply) => new(true, "", JsonSerializer.Serialize(reply, JsonSerializerOptions.Web));

    internal static string? Invalid(string account, bool own, bool windows)
        => own ? account == AdminAccountStates.OwnAccount ? null : "Unbekanntes Konto."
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
        return new(AdminAccountStates.Ok, LoggedOn: LoggedOn(account), Stamp: Load() is { } stamp && stamp.Account.Equals(account, StringComparison.OrdinalIgnoreCase) ? stamp.Id : null);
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

    private const string WindowsSet = """
        $name = $env:BASTION_ARG_NAME
        $pw = ConvertTo-SecureString $env:BASTION_ARG_PASSWORD -AsPlainText -Force
        $user = Get-LocalUser -Name $name -ErrorAction SilentlyContinue
        if ($user) { Set-LocalUser -Name $name -Password $pw }
        elseif ($env:BASTION_ARG_OWN -eq '1') { New-LocalUser -Name $name -Password $pw -FullName 'Bastion Admin' -Description 'Von Bastion verwaltet, das Kennwort wechselt von selbst.' | Out-Null }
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
        """;

    private static async Task<(bool Changed, string? Error)> WindowsAsync(string account, bool own, string password)
    {
        var r = await PowerShellRunner.RunAsync(WindowsSet, new Dictionary<string, string> { ["name"] = account, ["password"] = password, ["own"] = own ? "1" : "0" }, TimeSpan.FromSeconds(35));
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
        else if (await StepAsync("useradd", ["-m", "-s", "/bin/bash", "-c", "Bastion Admin", "--", account]) is { } create) return (false, create);
        if (await StepAsync("chpasswd", [], $"{account}:{password}\n") is { } set) return (false, set);
        return (true, await StepAsync("usermod", ["-aG", group, "--", account]) ?? await StepAsync("chage", ["-M", "-1", "-E", "-1", "--", account]));
    }

    // ---- Mac ----
    /// <summary>
    /// Kennwörter gehen über die Eingabe von dscl, nicht als Parameter, sonst stünden sie in der Prozessliste. Hat das Konto ein Secure Token,
    /// verlangt macOS das bisherige Kennwort.
    /// </summary>
    private static async Task<(bool, string?)> MacAsync(string account, string password, string? old)
    {
        var path = "/Users/" + account;
        if (await StepAsync("/usr/bin/dscl", [".", "-read", path, "UniqueID"]) is not null)
        {
            old = RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789", 32);
            if (await StepAsync("/usr/sbin/sysadminctl", ["-addUser", account, "-fullName", "Bastion Admin", "-password", old, "-admin"]) is { } create) return (false, create);
        }
        var error = old is { Length: > 0 } ? await MacPasswordAsync($"passwd {path} {old} {password}\n") : null;
        if (old is not { Length: > 0 } || error is not null) error = await MacPasswordAsync($"passwd {path} {password}\n");
        return error is not null ? (false, error) : (true, await StepAsync("/usr/sbin/dseditgroup", ["-o", "edit", "-a", account, "-t", "user", "admin"]));
    }

    private static async Task<string?> MacPasswordAsync(string command)
    {
        var (code, output) = await ExecAsync("/usr/bin/dscl", ["."], command);
        return code == 0 && !output.Contains("Error", StringComparison.OrdinalIgnoreCase) ? null : "macOS hat das Kennwort nicht angenommen: " + MacError(output);
    }

    /// <summary>Aus der Ausgabe von dscl nur die Fehler, ohne die Eingabe, in der das Kennwort stehen könnte.</summary>
    internal static string MacError(string output)
        => Regex.Match(output, @"eDS\w+|DS Error: -?\d+") is { Success: true } m ? m.Value : "Verzeichnisdienst meldet einen Fehler";

    // ---- Angemeldet? ----
    private static bool LoggedOn(string account)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return TerminalSessionActions.Sessions().Any(s => s.User.Split('\\') is var p && p[^1].Equals(account, StringComparison.OrdinalIgnoreCase) && (p.Length == 1 || p[0].Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase)));
            var (code, output) = ExecAsync("who", [], null).GetAwaiter().GetResult();
            return code == 0 && output.Split('\n').Any(l => l.Split(' ')[0] == account);
        }
        catch (InvalidOperationException) { return false; }
    }

    private static async Task<string?> StepAsync(string file, string[] args, string? input = null)
    {
        var (code, output) = await ExecAsync(file, args, input);
        return code == 0 ? null : $"{Path.GetFileName(file)} meldet Fehler {code}: {output.Trim()}";
    }

    private static async Task<(int Code, string Output)> ExecAsync(string file, string[] args, string? input)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        try
        {
            using var p = VerboseLog.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (input is not null) await p.StandardInput.WriteAsync(input);
            p.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { p.Kill(entireProcessTree: true); return (-1, "Keine Antwort nach 30 Sekunden."); }
            return (p.ExitCode, await output + await error);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException) { return (-1, ex.Message); }
    }
}
