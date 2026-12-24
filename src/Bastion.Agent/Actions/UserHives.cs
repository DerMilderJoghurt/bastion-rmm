using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Registrierung je Benutzer. Der Agent läuft als SYSTEM, sein HKEY_CURRENT_USER gehört also keinem Menschen. Bei angemeldeten Benutzern
/// ist der Zweig unter HKEY_USERS geladen. Bei den übrigen wird NTUSER.DAT nur für den einen Zugriff eingehängt: Solange sie es ist,
/// bekäme der Benutzer beim Anmelden ein vorübergehendes Profil.
/// </summary>
public static partial class UserHives
{
    /// <summary>Alle Einhängepunkte von Bastion beginnen so (Inventar und Editor).</summary>
    public const string MountPrefix = "Bastion";
    public const string System = "S-1-5-18";
    private const string Classes = @"Software\Classes";

    /// <summary>Dieselbe Datei lässt sich nicht zweimal einhängen, deshalb kommen Inventar und Editor nacheinander dran.</summary>
    private static readonly Lock Gate = new();
    private static bool _cleaned;

    [GeneratedRegex(@"^S-1-(5-21|12-1)(-\d{1,10}){3,8}$")] private static partial Regex PersonSid();

    public static bool IsPerson(string sid) => PersonSid().IsMatch(sid);

    /// <summary>Welche Datei und welcher Pfad darin zu einem Pfad unter HKEY_CURRENT_USER gehören. Software\Classes liegt in einer eigenen Datei.</summary>
    public static (bool Classes, string Inner) Locate(string subPath)
        => subPath.Equals(Classes, StringComparison.OrdinalIgnoreCase) ? (true, "")
            : subPath.StartsWith(Classes + "\\", StringComparison.OrdinalIgnoreCase) ? (true, subPath[(Classes.Length + 1)..])
            : (false, subPath);

    /// <summary>Benutzer mit Profil: der angemeldete zuerst, dann nach Namen, zuletzt SYSTEM.</summary>
    [SupportedOSPlatform("windows")]
    public static List<RegistryUserDto> List()
    {
        var active = ActiveSids();
        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        var loaded = users.GetSubKeyNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sids = Profiles().Select(p => p.Sid).Where(IsPerson).ToHashSet(StringComparer.OrdinalIgnoreCase);
        sids.UnionWith(loaded.Where(IsPerson));
        return [.. sids.Select(s => new RegistryUserDto(s, AccountName(s), active.Count > 0 && active[0] == s, loaded.Contains(s)))
            .OrderByDescending(u => u.Active).ThenByDescending(u => u.Loaded).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase),
            new RegistryUserDto(System, "SYSTEM", false, true)];
    }

    /// <summary>Öffnet einen Schlüssel im Zweig des Benutzers und führt <paramref name="action"/> darin aus. Er bekommt null, wenn es den Schlüssel nicht gibt.</summary>
    [SupportedOSPlatform("windows")]
    public static T Use<T>(string sid, string subPath, bool writable, Func<RegistryKey?, T> action)
    {
        if (sid != System && !IsPerson(sid)) throw new ArgumentException("Unbekannter Benutzer.");
        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        if (IsLoaded(users, sid))
        {
            using var key = users.OpenSubKey(subPath.Length == 0 ? sid : $@"{sid}\{subPath}", writable);
            return action(key);
        }
        var dir = Profiles().FirstOrDefault(p => p.Sid.Equals(sid, StringComparison.OrdinalIgnoreCase)).Directory
            ?? throw new ArgumentException("Diesen Benutzer gibt es auf dem Gerät nicht (mehr).");
        var (classes, rest) = Locate(subPath);
        var file = classes ? Path.Combine(dir, "AppData", "Local", "Microsoft", "Windows", "UsrClass.dat") : Path.Combine(dir, "NTUSER.DAT");
        if (!File.Exists(file)) return classes ? action(null) : throw new ArgumentException("Zu diesem Benutzer gibt es keine Registrierungsdatei.");
        return Mounted(sid, file, users, hive =>
        {
            if (rest.Length == 0) return action(hive(writable));
            using var root = hive(false);
            using var key = root.OpenSubKey(rest, writable);
            return action(key);
        }) is { Done: true } result ? result.Value!
            : throw new IOException("Die Registrierung dieses Benutzers ließ sich nicht laden. Vielleicht meldet er sich gerade an oder ab. Bitte gleich noch einmal versuchen.");
    }

    /// <summary>Hängt eine Registrierungsdatei ein, führt <paramref name="action"/> aus und hängt sie wieder aus.</summary>
    [SupportedOSPlatform("windows")]
    public static (bool Done, T? Value) Mounted<T>(string sid, string file, RegistryKey users, Func<Func<bool, RegistryKey>, T> action)
    {
        lock (Gate)
        {
            Clean(users);
            var mount = $"{MountPrefix}_{sid}";
            // Inzwischen angemeldet: Dann hält Windows die Datei selbst.
            if (IsLoaded(users, sid) || !RegTool("load", $@"HKU\{mount}", file)) return (false, default);
            RegistryKey? root = null;
            try
            {
                return (true, action(writable => root = users.OpenSubKey(mount, writable) ?? throw new IOException("Die Registrierung des Benutzers ließ sich nicht öffnen.")));
            }
            finally
            {
                root?.Dispose();
                Unload(mount);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsLoaded(RegistryKey users, string sid)
    {
        using var key = users.OpenSubKey(sid);
        return key is not null;
    }

    /// <summary>Angemeldet, sein Zweig ist also unter HKEY_USERS geladen.</summary>
    [SupportedOSPlatform("windows")]
    public static bool Loaded(string sid)
    {
        using var users = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64);
        return IsLoaded(users, sid);
    }

    /// <summary>Reste eines abgebrochenen Agents aushängen, einmal je Start.</summary>
    [SupportedOSPlatform("windows")]
    private static void Clean(RegistryKey users)
    {
        if (_cleaned) return;
        _cleaned = true;
        foreach (var name in users.GetSubKeyNames().Where(IsMount)) Unload(name);
    }

    /// <summary>Einhängepunkt von Bastion? Bis Agent 0.67.1 hießen sie „BastionInv_…“.</summary>
    public static bool IsMount(string name) => name.StartsWith(MountPrefix + "_S-1-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("BastionInv_S-1-", StringComparison.OrdinalIgnoreCase);

    [SupportedOSPlatform("windows")]
    private static void Unload(string mount)
    {
        // Aushängen geht erst, wenn kein Handle mehr offen ist. Virenscanner halten den Zweig manchmal kurz fest.
        for (var i = 0; i < 5; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers();
            if (RegTool("unload", $@"HKU\{mount}", null)) return;
            Thread.Sleep(300);
        }
        // Beim nächsten Zugriff noch einmal versuchen.
        _cleaned = false;
    }

    /// <summary>Profile aus der ProfileList, geprüft auf harmlose SIDs.</summary>
    [SupportedOSPlatform("windows")]
    public static List<(string Sid, string Directory)> Profiles()
    {
        var result = new List<(string, string)>();
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var profiles = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (profiles is null) return result;
        foreach (var sid in profiles.GetSubKeyNames().Where(IsPerson))
        {
            using var p = profiles.OpenSubKey(sid);
            if (p?.Text("ProfileImagePath") is string dir) result.Add((sid, Environment.ExpandEnvironmentVariables(dir)));
        }
        return result;
    }

    /// <summary>„PC\Name“ zur SID, ohne Treffer die SID selbst (gelöschtes Konto, Domäne nicht erreichbar).</summary>
    [SupportedOSPlatform("windows")]
    public static string AccountName(string sid)
    {
        try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return sid; }
    }

    /// <summary>Angemeldete Benutzer; zuerst der am Bildschirm, dann aktive und zuletzt getrennte Sitzungen.</summary>
    [SupportedOSPlatform("windows")]
    private static List<string> ActiveSids()
    {
        var console = Native.WTSGetActiveConsoleSessionId();
        var result = new List<string>();
        foreach (var session in WindowsSessions.List().OrderByDescending(s => s.Id == console).ThenByDescending(s => s.State == "Aktiv"))
        {
            if (!Native.WTSQueryUserToken(session.Id, out var token)) continue;
            try
            {
                using var identity = new WindowsIdentity(token);
                if (identity.User?.Value is { } sid && !result.Contains(sid)) result.Add(sid);
            }
            finally { CloseHandle(token); }
        }
        return result;
    }

    /// <summary>reg.exe load/unload (setzt die nötigen Privilegien selbst).</summary>
    [SupportedOSPlatform("windows")]
    private static bool RegTool(string op, string key, string? file)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            psi.ArgumentList.Add(op); psi.ArgumentList.Add(key);
            if (file is not null) psi.ArgumentList.Add(file);
            using var p = VerboseLog.Start(psi)!;
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            if (!p.WaitForExit(15000)) { p.Kill(); return false; }
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is global::System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
