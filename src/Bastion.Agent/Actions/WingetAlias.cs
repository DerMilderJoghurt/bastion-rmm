using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Bastion.Agent.Actions;

/// <summary>
/// Der Verweis auf winget im Profil eines Benutzers (ab 0.106.0). Das winget aus dem geschützten Programmordner startet Windows nicht mit dem Token eines Benutzers
/// (0xC0000022), nur über diesen Verweis. In dessen Ordner darf der Benutzer selbst schreiben, deshalb wird vor einem Start mit erhöhten Rechten geprüft, wohin er führt.
/// </summary>
internal static partial class WingetAlias
{
    /// <summary>Der Weg vom Profilordner aus, damit im Aufruf kein Leerzeichen und kein Sonderzeichen aus dem Benutzernamen steht.</summary>
    public const string Relative = @"AppData\Local\Microsoft\WindowsApps\winget.exe";

    [GeneratedRegex(@"^[A-Z]:\\Program Files\\WindowsApps\\Microsoft\.DesktopAppInstaller_[0-9A-Za-z._]+__8wekyb3d8bbwe\\winget\.exe$", RegexOptions.IgnoreCase)] private static partial Regex Genuine();

    /// <summary>Das Ziel aus den rohen Daten des Verweises, null = kein Verweis auf eine App.</summary>
    internal static string? Target(ReadOnlySpan<byte> data)
    {
        // Kennung, Länge und Reserve, dann die Fassung und die Texte: Paket, App, Ziel.
        if (data.Length < 12 || BitConverter.ToUInt32(data) != 0x8000001B || BitConverter.ToUInt32(data[8..]) != 3) return null;
        var texts = Encoding.Unicode.GetString(data[12..(data.Length - data.Length % 2)]).Split('\0');
        return texts.Length > 3 ? texts[2] : null;
    }

    internal static bool IsGenuine(string? target) => target is not null && Genuine().IsMatch(target);

    /// <summary>
    /// Öffnet den Verweis und gibt ihn erst wieder frei, wenn der Aufrufer ihn schließt. Solange kann ihn niemand austauschen.
    /// null = es gibt ihn nicht, oder er führt woanders hin.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static SafeFileHandle? Hold(string profile)
    {
        const uint read = 0x80000000, shareRead = 1, openExisting = 3, reparsePoint = 0x00200000, getReparsePoint = 0x000900A8;
        var handle = CreateFile(Path.Combine(profile, Relative), read, shareRead, IntPtr.Zero, openExisting, reparsePoint, IntPtr.Zero);
        var data = new byte[16 * 1024];
        if (!handle.IsInvalid && DeviceIoControl(handle, getReparsePoint, IntPtr.Zero, 0, data, data.Length, out var length, IntPtr.Zero) && IsGenuine(Target(data.AsSpan(0, length)))) return handle;
        handle.Dispose();
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr input, int inputLength, byte[] output, int outputLength, out int returned, IntPtr overlapped);
}
