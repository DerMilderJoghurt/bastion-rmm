using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Remote.Windows;

/// <summary>
/// Monitore auflisten und die Auflösung für die Dauer der Sitzung ändern. Die Änderung wird nicht in die
/// Registry geschrieben und beim Trennen zurückgestellt.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDisplayControl : IDisplayControl
{
    private sealed record MonitorEntry(RemoteMonitor Info, string Device);

    private List<MonitorEntry> _entries = [];
    private readonly HashSet<string> _changed = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<RemoteMonitor> Monitors()
    {
        var originX = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
        var originY = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
        var found = new List<(Native.RECT Rect, bool Primary, string Device)>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Native.RECT _, IntPtr _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(monitor, ref info))
                found.Add((info.rcMonitor, (info.dwFlags & Native.MONITORINFOF_PRIMARY) != 0, info.szDevice));
            return true;
        }, IntPtr.Zero);

        // Hauptmonitor zuerst, dann von links nach rechts.
        _entries = found
            .OrderByDescending(m => m.Primary).ThenBy(m => m.Rect.Left).ThenBy(m => m.Rect.Top)
            .Select((m, i) => new MonitorEntry(new RemoteMonitor(i,
                $"Monitor {i + 1}{(m.Primary ? " (Haupt)" : "")}",
                m.Rect.Left - originX, m.Rect.Top - originY, m.Rect.Right - m.Rect.Left, m.Rect.Bottom - m.Rect.Top, m.Primary), m.Device))
            .ToList();
        return _entries.Select(e => e.Info).ToList();
    }

    public bool CanChangeResolution => true;
    public bool ResolutionChanged => _changed.Count > 0;

    private string? Device(int monitor)
    {
        if (_entries.Count == 0) Monitors();
        var entry = monitor >= 0 && monitor < _entries.Count ? _entries[monitor] : _entries.FirstOrDefault(e => e.Info.Primary);
        return entry?.Device;
    }

    public IReadOnlyList<RemoteDisplayMode> Modes(int monitor)
    {
        var device = Device(monitor);
        if (device is null) return [];
        var modes = new HashSet<RemoteDisplayMode>();
        var mode = NewMode();
        for (var i = 0; Native.EnumDisplaySettings(device, i, ref mode); i++)
        {
            if (mode.dmBitsPerPel >= 32 && mode.dmPelsWidth >= 800 && mode.dmPelsHeight >= 600)
                modes.Add(new RemoteDisplayMode(mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency));
            mode = NewMode();
        }
        return modes.OrderByDescending(m => m.Width * m.Height).ThenByDescending(m => m.Hz).ToList();
    }

    public RemoteDisplayMode? CurrentMode(int monitor)
    {
        var device = Device(monitor);
        var mode = NewMode();
        return device is not null && Native.EnumDisplaySettings(device, Native.ENUM_CURRENT_SETTINGS, ref mode)
            ? new RemoteDisplayMode(mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency)
            : null;
    }

    public bool SetMode(int monitor, RemoteDisplayMode wanted)
    {
        var device = Device(monitor);
        if (device is null) return false;
        var mode = NewMode();
        if (!Native.EnumDisplaySettings(device, Native.ENUM_CURRENT_SETTINGS, ref mode)) return false;
        mode.dmPelsWidth = wanted.Width;
        mode.dmPelsHeight = wanted.Height;
        mode.dmFields = Native.DM_PELSWIDTH | Native.DM_PELSHEIGHT;
        if (wanted.Hz > 0)
        {
            mode.dmDisplayFrequency = wanted.Hz;
            mode.dmFields |= Native.DM_DISPLAYFREQUENCY;
        }
        // Flags 0 = nur für jetzt, nicht dauerhaft in der Registry.
        if (Native.ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, 0, IntPtr.Zero) != Native.DISP_CHANGE_SUCCESSFUL) return false;
        _changed.Add(device);
        return true;
    }

    public void RestoreModes()
    {
        foreach (var device in _changed)
            Native.ChangeDisplaySettingsEx(device, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        _changed.Clear();
    }

    private static Native.DEVMODE NewMode() => new()
    {
        dmDeviceName = "",
        dmFormName = "",
        dmSize = (short)Marshal.SizeOf<Native.DEVMODE>(),
    };
}

/// <summary>Hintergrundbild, Fensterinhalt beim Ziehen und Animationen abschalten, am Ende zurückstellen.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsDesktopTweaks : IDesktopTweaks
{
    private string? _wallpaper;
    private int _dragFull, _clientAnim, _menuAnim, _comboAnim;

    public bool Active { get; private set; }

    public bool Declutter()
    {
        if (Active) return true;
        var buffer = new System.Text.StringBuilder(520);
        _wallpaper = Native.SystemParametersInfo(Native.SPI_GETDESKWALLPAPER, (uint)buffer.Capacity, buffer, 0) ? buffer.ToString() : null;
        Native.SystemParametersInfo(Native.SPI_GETDRAGFULLWINDOWS, 0, ref _dragFull, 0);
        Native.SystemParametersInfo(Native.SPI_GETCLIENTAREAANIMATION, 0, ref _clientAnim, 0);
        Native.SystemParametersInfo(Native.SPI_GETMENUANIMATION, 0, ref _menuAnim, 0);
        Native.SystemParametersInfo(Native.SPI_GETCOMBOBOXANIMATION, 0, ref _comboAnim, 0);

        // Ohne SPIF_UPDATEINIFILE: gilt nur jetzt, nicht dauerhaft im Profil.
        var ok = Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, "", Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETDRAGFULLWINDOWS, 0, IntPtr.Zero, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETCLIENTAREAANIMATION, 0, IntPtr.Zero, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETMENUANIMATION, 0, IntPtr.Zero, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETCOMBOBOXANIMATION, 0, IntPtr.Zero, Native.SPIF_SENDCHANGE);
        Active = true;
        return ok;
    }

    public void Restore()
    {
        if (!Active) return;
        Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, _wallpaper ?? "", Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETDRAGFULLWINDOWS, (uint)_dragFull, IntPtr.Zero, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETCLIENTAREAANIMATION, 0, (IntPtr)_clientAnim, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETMENUANIMATION, 0, (IntPtr)_menuAnim, Native.SPIF_SENDCHANGE);
        Native.SystemParametersInfo(Native.SPI_SETCOMBOBOXANIMATION, 0, (IntPtr)_comboAnim, Native.SPIF_SENDCHANGE);
        Active = false;
    }
}

/// <summary>Text-Zwischenablage (CF_UNICODETEXT).</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsClipboard : IClipboardAccess
{
    public long Sequence => Native.GetClipboardSequenceNumber();

    public string? GetText()
    {
        if (!Native.IsClipboardFormatAvailable(Native.CF_UNICODETEXT) || !Open()) return null;
        try
        {
            var handle = Native.GetClipboardData(Native.CF_UNICODETEXT);
            if (handle == IntPtr.Zero) return null;
            var ptr = Native.GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                var maxChars = (int)Math.Min((ulong)Native.GlobalSize(handle) / 2, RemoteDesktopProtocol.MaxClipboardChars);
                var text = Marshal.PtrToStringUni(ptr, maxChars);
                var end = text.IndexOf('\0');
                return end >= 0 ? text[..end] : text;
            }
            finally
            {
                Native.GlobalUnlock(handle);
            }
        }
        finally
        {
            Native.CloseClipboard();
        }
    }

    public void SetText(string text)
    {
        if (!Open()) throw new InvalidOperationException("Zwischenablage ist belegt.");
        try
        {
            Native.EmptyClipboard();
            var bytes = (text.Length + 1) * 2;
            var mem = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (UIntPtr)bytes);
            if (mem == IntPtr.Zero) return;
            var ptr = Native.GlobalLock(mem);
            Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
            Marshal.WriteInt16(ptr, text.Length * 2, 0);
            Native.GlobalUnlock(mem);
            // Gehört danach dem System, nur bei Fehler selbst freigeben.
            if (Native.SetClipboardData(Native.CF_UNICODETEXT, mem) == IntPtr.Zero)
                Native.GlobalFree(mem);
        }
        finally
        {
            Native.CloseClipboard();
        }
    }

    private static bool Open()
    {
        // Andere Programme halten die Zwischenablage manchmal kurz fest.
        for (var i = 0; i < 5; i++)
        {
            if (Native.OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(20);
        }
        return false;
    }
}

/// <summary>Sitzungen auf dem Gerät (Konsole und Remotedesktop) für die Auswahl in der Fernwartung.</summary>
[SupportedOSPlatform("windows")]
public static class WindowsSessions
{
    public static List<RemoteSessionEntry> List()
    {
        var result = new List<RemoteSessionEntry>();
        if (!Native.WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buffer, out var count)) return result;
        try
        {
            var console = Native.WTSGetActiveConsoleSessionId();
            var size = Marshal.SizeOf<Native.WTS_SESSION_INFO>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<Native.WTS_SESSION_INFO>(buffer + i * size);
                if (info.SessionId == 0) continue; // Dienste-Sitzung
                var station = Marshal.PtrToStringUni(info.pWinStationName) ?? "";
                var user = Query(info.SessionId, Native.WTSUserName);
                var domain = Query(info.SessionId, Native.WTSDomainName);
                var isConsole = info.SessionId == console;
                if (user.Length == 0 && !isConsole) continue; // leere Listener-Sitzungen
                var state = info.State switch { 0 => "Aktiv", 1 => "Verbunden", 4 => "Getrennt", _ => "Sonstiges" };
                result.Add(new RemoteSessionEntry(info.SessionId, station.Length > 0 ? station : $"Sitzung {info.SessionId}",
                    user.Length == 0 ? "" : domain.Length > 0 ? $"{domain}\\{user}" : user, state, isConsole));
            }
        }
        finally
        {
            Native.WTSFreeMemory(buffer);
        }
        return result;
    }

    internal static string Query(uint session, int infoClass)
    {
        if (!Native.WTSQuerySessionInformation(IntPtr.Zero, session, infoClass, out var buffer, out _)) return "";
        try { return Marshal.PtrToStringUni(buffer) ?? ""; }
        finally { Native.WTSFreeMemory(buffer); }
    }
}
