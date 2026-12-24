using System.Diagnostics;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>Was das Betriebssystem über ein lokales Konto weiß und wie man es umbenennt, ein- und ausblendet (ab 0.75.0).</summary>
public static class OwnAccount
{
    /// <param name="Id">SID bzw. Benutzernummer.</param>
    /// <param name="Marked">Trägt die Beschreibung, die Bastion beim Anlegen setzt. Ändern kann sie nur ein Administrator, deshalb zählt das nur unter Windows.</param>
    public sealed record Local(string Name, string Id, bool Marked = false);

    internal const string Marker = "Von Bastion verwaltet, das Kennwort wechselt von selbst.";

    /// <summary>Sucht nach Namen und nach Kennung.</summary>
    public static async Task<IReadOnlyList<Local>> FindAsync(IReadOnlyList<string> names, string? id)
    {
        if (OperatingSystem.IsWindows())
        {
            var r = await PowerShellRunner.RunAsync("""
                $names = $env:BASTION_ARG_NAMES -split '\|'
                Get-LocalUser | Where-Object { $names -contains $_.Name -or ($env:BASTION_ARG_ID -and $_.SID.Value -eq $env:BASTION_ARG_ID) } | ForEach-Object { "$($_.SID.Value)|$([int]($_.Description -eq $env:BASTION_ARG_MARKER))|$($_.Name)" }
                """, new Dictionary<string, string> { ["names"] = string.Join('|', names), ["id"] = id ?? "", ["marker"] = Marker }, TimeSpan.FromSeconds(35));
            if (r.ExitCode != 0) throw new InvalidOperationException(r.Error.Length > 0 ? r.Error : "Die lokalen Konten ließen sich nicht lesen.");
            return r.Output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('|', 3)).Where(f => f.Length == 3).Select(f => new Local(f[2], f[0], f[1] == "1")).ToList();
        }
        if (OperatingSystem.IsMacOS())
        {
            var (code, output) = await ExecAsync("/usr/bin/dscl", [".", "-list", "/Users", "UniqueID"], null);
            if (code != 0) throw new InvalidOperationException("Die lokalen Konten ließen sich nicht lesen.");
            return output.Split('\n').Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(f => f.Length == 2 && (names.Contains(f[0]) || f[1] == id)).Select(f => new Local(f[0], f[1])).ToList();
        }
        return File.ReadLines("/etc/passwd").Select(l => l.Split(':')).Where(f => f.Length > 2 && (names.Contains(f[0]) || f[2] == id)).Select(f => new Local(f[0], f[2])).ToList();
    }

    /// <summary>
    /// Entscheidet, welches Konto Bastion gehört. Das ist nur eines mit der gemerkten Kennung, mit der Beschreibung von Bastion oder das alte
    /// „bastion-admin“ aus Agent 0.74.0, der sich noch keine Kennung merkte.
    /// </summary>
    /// <param name="id">Gemerkte Kennung. Unter Mac und Linux kann ein anderes Konto sie später erben, dort muss auch der gemerkte Name stimmen.</param>
    /// <returns>Mine: das eigene Konto. Foreign: Der gewünschte Name gehört einem anderen.</returns>
    internal static (Local? Mine, bool Foreign) Pick(IReadOnlyList<Local> found, string wanted, string? id, string? knownAs, bool windows)
    {
        static bool Is(Local l, string name) => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
        var named = found.FirstOrDefault(l => Is(l, wanted));
        var mine = found.FirstOrDefault(l => id is not null && l.Id == id && l.Id != "0" && (windows || l.Name == knownAs)) ?? (named is { Marked: true } ? named : null) ?? found.FirstOrDefault(l => id is null && Is(l, AdminAccountStates.OwnAccount) && l.Id != "0");
        return (mine, named is not null && named != mine);
    }

    /// <returns>null = umbenannt, sonst warum nicht. Das Kennwort bleibt dabei gleich.</returns>
    public static async Task<string?> RenameAsync(Local account, string name)
    {
        if (OperatingSystem.IsWindows())
        {
            var r = await PowerShellRunner.RunAsync("Rename-LocalUser -SID $env:BASTION_ARG_ID -NewName $env:BASTION_ARG_NAME", new Dictionary<string, string> { ["id"] = account.Id, ["name"] = name }, TimeSpan.FromSeconds(35));
            if (r.ExitCode != 0) return r.Error.Length > 0 ? r.Error : "Windows hat einen Fehler gemeldet.";
            // Ein alter Eintrag ohne Konto stört nicht, soll aber auch nicht liegen bleiben.
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(HiddenKey, writable: true);
            key?.DeleteValue(account.Name, throwOnMissingValue: false);
            return null;
        }
        if (OperatingSystem.IsMacOS()) return NoRename;
        var entry = File.ReadLines("/etc/passwd").Select(l => l.Split(':')).FirstOrDefault(f => f.Length > 5 && f[2] == account.Id && f[0] == account.Name);
        if (entry is null) return "Das Konto gibt es nicht mehr.";
        string home = $"/home/{name}";
        var move = entry[5] == $"/home/{account.Name}" && !Path.Exists(home);
        if (await StepAsync("usermod", [.. move ? new[] { "-m", "-d", home } : [], "-l", name, "--", account.Name]) is { } error) return error;
        // Die gleichnamige Gruppe mitnehmen, wenn das geht. Ohne sie funktioniert das Konto genauso.
        if (File.ReadLines("/etc/group").Any(l => l.StartsWith(account.Name + ":", StringComparison.Ordinal))) await StepAsync("groupmod", ["-n", name, "--", account.Name]);
        return null;
    }

    internal const string NoRename = "Auf dem Mac lässt sich ein Konto nicht sicher umbenennen.";
    private const string HiddenKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\SpecialAccounts\UserList";

    /// <summary>Schaltet genau das Konto mit diesem Namen und dieser Kennung ein oder aus und blendet es bei der Windows-Anmeldung ein oder aus.</summary>
    /// <returns>null = erledigt.</returns>
    public static async Task<string?> SetAccessAsync(string account, string id, bool active, bool hidden)
    {
        if (!(await FindAsync([account], id)).Any(l => l.Id == id && l.Name.Equals(account, StringComparison.OrdinalIgnoreCase))) return $"Das Konto „{account}“ gibt es am Gerät nicht mehr.";
        if (OperatingSystem.IsWindows())
        {
            // Beim Freigeben erst einblenden, beim Schließen zuletzt: Bricht es dazwischen ab, ist das Konto eher sichtbar als unauffindbar.
            using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(HiddenKey);
            if (!hidden) key.DeleteValue(account, throwOnMissingValue: false);
            var r = await PowerShellRunner.RunAsync(active ? "Enable-LocalUser -SID $env:BASTION_ARG_ID" : "Disable-LocalUser -SID $env:BASTION_ARG_ID", new Dictionary<string, string> { ["id"] = id }, TimeSpan.FromSeconds(35));
            if (r.ExitCode != 0) return r.Error.Length > 0 ? r.Error : "Windows hat einen Fehler gemeldet.";
            if (hidden) key.SetValue(account, 0, Microsoft.Win32.RegistryValueKind.DWord);
            return null;
        }
        // Unter Linux gilt ein abgelaufenes Konto für jede Anmeldung, auch per SSH-Schlüssel.
        return OperatingSystem.IsMacOS() ? await StepAsync("/usr/bin/pwpolicy", ["-u", account, active ? "-enableuser" : "-disableuser"]) : await StepAsync("chage", ["-E", active ? "-1" : "0", "--", account]);
    }

    /// <summary>Ist gerade jemand mit dem Konto angemeldet?</summary>
    internal static bool LoggedOn(string account)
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

    internal static async Task<string?> StepAsync(string file, string[] args, string? input = null)
    {
        var (code, output) = await ExecAsync(file, args, input);
        return code == 0 ? null : $"{Path.GetFileName(file)} meldet Fehler {code}: {output.Trim()}";
    }

    internal static async Task<(int Code, string Output)> ExecAsync(string file, string[] args, string? input)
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
