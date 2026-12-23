using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Microsoft.Win32;

namespace Bastion.Agent.Remote.Windows;

/// <summary>Effekte, die „Desktop entschlacken“ abschaltet.</summary>
/// <param name="DragFull">Fensterinhalt beim Ziehen anzeigen.</param>
/// <param name="ClientArea">Animationen in Fenstern.</param>
public sealed record DesktopEffects(bool DragFull, bool ClientArea, bool Menu, bool Combo)
{
    public static readonly DesktopEffects Off = new(false, false, false, false);

    /// <summary>So stehen sie im Profil des Benutzers (Control Panel\Desktop).</summary>
    /// <param name="mask">UserPreferencesMask. Bit n gehört zu SystemParametersInfo 0x1000 + 2n.</param>
    internal static DesktopEffects? FromProfile(string? dragFullWindows, byte[]? mask)
    {
        if (dragFullWindows is null || mask is not { Length: >= 5 }) return null;
        const int menu = 1, combo = 2, clientArea = 33;
        bool Bit(int n) => (mask[n / 8] >> (n % 8) & 1) != 0;
        return new(dragFullWindows != "0", Bit(clientArea), Bit(menu), Bit(combo));
    }

    /// <summary>
    /// Worauf nach dem Entschlacken zurückzustellen ist. Der Zustand von jetzt taugt nur bedingt: Hat eine andere Fernwartung schon
    /// entschlackt oder ist eine frühere abgebrochen, ist alles aus. Bastion ändert das Profil nie, dort steht also, was der Benutzer will.
    /// Remotedesktop schaltet Effekte für seine Sitzung selbst ab, dort gilt der Zustand von jetzt.
    /// </summary>
    internal static DesktopEffects Original(DesktopEffects now, DesktopEffects? saved, DesktopEffects? profile, bool remoteDesktop)
        => saved ?? (remoteDesktop ? now : profile ?? now);
}

/// <summary>Hintergrundbild, Fensterinhalt beim Ziehen und Animationen abschalten, am Ende zurückstellen.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDesktopTweaks : IDesktopTweaks
{
    /// <summary>Merkt sich je Sitzung den Zustand vor dem Entschlacken. Flüchtig: Ein Neustart räumt ihn mit den Änderungen selbst weg.</summary>
    private const string SavedPath = @"SOFTWARE\Bastion\RemoteDesktopEffects";
    private const string ProfilePath = @"Control Panel\Desktop";

    private sealed record Saved(DesktopEffects Effects, string Wallpaper, int ProcessId);

    private readonly uint _session = (uint)Process.GetCurrentProcess().SessionId;
    private Saved? _original;

    public bool Active { get; private set; }

    public WindowsDesktopTweaks()
    {
        // Die letzte Fernwartung wurde abgebrochen, ohne zurückzustellen.
        try { if (Load() is { } left && !IsRunning(left.ProcessId)) Apply(left); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    public bool Declutter()
    {
        if (Active) return true;
        _original = Load() ?? Current();
        Save(_original with { ProcessId = Environment.ProcessId });
        // Ohne SPIF_UPDATEINIFILE: gilt nur jetzt, nicht dauerhaft im Profil.
        var ok = Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, "", Native.SPIF_SENDCHANGE);
        Set(DesktopEffects.Off);
        Active = true;
        return ok;
    }

    /// <summary>Auch ohne vorheriges Entschlacken: Dann holt es Geräte zurück, die mit einer älteren Version hängen geblieben sind.</summary>
    public void Restore()
    {
        Apply(_original ?? Load() ?? Current());
        _original = null;
        Active = false;
    }

    private void Apply(Saved original)
    {
        if (original.Wallpaper.Length > 0) Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, original.Wallpaper, Native.SPIF_SENDCHANGE);
        Set(original.Effects);
        using var saved = Registry.LocalMachine.OpenSubKey(SavedPath, writable: true);
        saved?.DeleteSubKeyTree(_session.ToString(), throwOnMissingSubKey: false);
    }

    private Saved Current()
    {
        var buffer = new System.Text.StringBuilder(520);
        var wallpaper = Native.SystemParametersInfo(Native.SPI_GETDESKWALLPAPER, (uint)buffer.Capacity, buffer, 0) ? buffer.ToString() : "";
        var now = new DesktopEffects(Get(Native.SPI_GETDRAGFULLWINDOWS), Get(Native.SPI_GETCLIENTAREAANIMATION), Get(Native.SPI_GETMENUANIMATION), Get(Native.SPI_GETCOMBOBOXANIMATION));
        // Der Helfer läuft als SYSTEM, sein eigenes HKCU ist nicht das des Benutzers.
        using var profile = UserSid() is { } sid ? Registry.Users.OpenSubKey($@"{sid}\{ProfilePath}") : null;
        var wanted = DesktopEffects.FromProfile(profile?.GetValue("DragFullWindows") as string, profile?.GetValue("UserPreferencesMask") as byte[]);
        if (wallpaper.Length == 0) wallpaper = profile?.GetValue("WallPaper") as string ?? "";
        return new(DesktopEffects.Original(now, null, wanted, Native.GetSystemMetrics(Native.SM_REMOTESESSION) != 0), wallpaper, Environment.ProcessId);
    }

    private static bool Get(uint action)
    {
        var value = 0;
        Native.SystemParametersInfo(action, 0, ref value, 0);
        return value != 0;
    }

    private static void Set(DesktopEffects e)
    {
        Native.SystemParametersInfo(Native.SPI_SETDRAGFULLWINDOWS, e.DragFull ? 1u : 0u, IntPtr.Zero, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETCLIENTAREAANIMATION, 0, e.ClientArea ? 1 : 0, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETMENUANIMATION, 0, e.Menu ? 1 : 0, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETCOMBOBOXANIMATION, 0, e.Combo ? 1 : 0, Native.SPIF_SENDCHANGE);
    }

    private string? UserSid()
    {
        if (!Native.WTSQueryUserToken(_session, out var token)) return null;
        try
        {
            using var user = new WindowsIdentity(token);
            return user.User?.Value;
        }
        finally { Native.CloseHandle(token); }
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var p = Process.GetProcessById(processId);
            using var self = Process.GetCurrentProcess();
            return p.ProcessName == self.ProcessName;
        }
        catch (ArgumentException) { return false; }
    }

    // Eine zweite Fernwartung findet hier den echten Ausgangszustand und nicht den schon entschlackten.
    private Saved? Load()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{SavedPath}\{_session}");
        // Dieselbe Sitzungsnummer kann inzwischen jemand anderem gehören.
        if (key?.GetValue("User") is not string user || user != (UserSid() ?? "")) return null;
        bool On(string name) => key.GetValue(name) is 1;
        return new(new(On("DragFull"), On("ClientArea"), On("Menu"), On("Combo")), key.GetValue("Wallpaper") as string ?? "", key.GetValue("Process") as int? ?? 0);
    }

    private void Save(Saved s)
    {
        using var all = Registry.LocalMachine.CreateSubKey(SavedPath, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
        using var key = all.CreateSubKey(_session.ToString(), RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
        void Flag(string name, bool on) => key.SetValue(name, on ? 1 : 0, RegistryValueKind.DWord);
        Flag("DragFull", s.Effects.DragFull);
        Flag("ClientArea", s.Effects.ClientArea);
        Flag("Menu", s.Effects.Menu);
        Flag("Combo", s.Effects.Combo);
        key.SetValue("Wallpaper", s.Wallpaper);
        key.SetValue("User", UserSid() ?? "");
        key.SetValue("Process", s.ProcessId, RegistryValueKind.DWord);
    }
}
