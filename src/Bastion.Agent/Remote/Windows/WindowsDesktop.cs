using System.ComponentModel;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Windows;

/// <summary>
/// Hält den Thread auf dem Desktop, der gerade Eingaben bekommt. Beim Sperren, bei der Anmeldung oder
/// bei UAC-Abfragen wechselt Windows auf den Desktop "Winlogon"; als SYSTEM darf der Helfer mitwechseln.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsDesktop : IDisposable
{
    private IntPtr _current;
    private string? _name;

    public static void MakeDpiAware()
    {
        // Pro Monitor DPI-bewusst: Maße und Koordinaten sind echte Pixel, nicht skaliert.
        Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
    }

    /// <summary>Wechselt bei Bedarf auf den Eingabedesktop. True, wenn gewechselt wurde.</summary>
    public bool Sync()
    {
        var desktop = Native.OpenInputDesktop(0, false, Native.DESKTOP_GENERIC_ALL);
        if (desktop == IntPtr.Zero)
            return false; // kurzzeitig nicht erreichbar, beim nächsten Mal erneut
        var name = NameOf(desktop);
        if (name == _name)
        {
            Native.CloseDesktop(desktop);
            return false;
        }
        if (!Native.SetThreadDesktop(desktop))
        {
            var error = new Win32Exception();
            Native.CloseDesktop(desktop);
            throw error;
        }
        if (_current != IntPtr.Zero)
            Native.CloseDesktop(_current);
        _current = desktop;
        _name = name;
        return true;
    }

    public string? Name => _name;

    /// <summary>Nächstes <see cref="Sync"/> wechselt sicher neu (z. B. nach "Zugriff verweigert" beim Aufnehmen).</summary>
    public void Invalidate() => _name = null;

    internal static string NameOf(IntPtr desktop)
    {
        var buffer = new char[256];
        return Native.GetUserObjectInformation(desktop, Native.UOI_NAME, buffer, buffer.Length * 2, out _)
            ? new string(buffer).TrimEnd('\0')
            : "";
    }

    public void Dispose()
    {
        if (_current != IntPtr.Zero)
        {
            Native.CloseDesktop(_current);
            _current = IntPtr.Zero;
        }
    }
}
