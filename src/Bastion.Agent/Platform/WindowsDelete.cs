using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Bastion.Agent.Platform;

/// <summary>
/// Löscht in Ordnern, in denen auch Benutzer schreiben dürfen (ab 0.66.0). Ein Benutzer könnte dort einen Ordner im letzten
/// Moment gegen eine Verknüpfung tauschen, damit der Dienst mit seinen Rechten woanders löscht. Deshalb wird erst geöffnet, dann
/// geprüft, wo das Geöffnete wirklich liegt, und genau das gelöscht.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsDelete
{
    private const uint DeleteAccess = 0x10000, ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x2000000, OpenReparsePoint = 0x200000;
    private const int DispositionInfo = 4, DispositionInfoEx = 21;
    private const int DeletePosixIgnoreReadOnly = 0x1 | 0x2 | 0x10;

    /// <param name="folder">Muss beim Öffnen wirklich oberhalb der Datei liegen, ohne Verknüpfung dazwischen.</param>
    /// <returns>false, wenn die Datei in Benutzung, ein Ordner nicht leer oder der Ort ein anderer ist.</returns>
    public static bool Inside(string folder, string path)
    {
        using var file = CreateFileW(@"\\?\" + path, DeleteAccess, ShareAll, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (file.IsInvalid) return false;
        if (FinalPath(file) is not { } real || !real.StartsWith(@"\\?\" + folder.TrimEnd('\\') + '\\', StringComparison.OrdinalIgnoreCase)) return false;
        var flags = DeletePosixIgnoreReadOnly;
        if (SetFileInformationByHandle(file, DispositionInfoEx, ref flags, sizeof(int))) return true;
        // Vor Windows 10 1809 und auf FAT gibt es nur die alte Form.
        var yes = 1;
        return SetFileInformationByHandle(file, DispositionInfo, ref yes, 1);
    }

    private static string? FinalPath(SafeFileHandle file)
    {
        var buffer = new char[1024];
        var length = GetFinalPathNameByHandleW(file, buffer, buffer.Length, 0);
        if (length > buffer.Length) length = GetFinalPathNameByHandleW(file, buffer = new char[length], length, 0);
        return length > 0 && length <= buffer.Length ? new string(buffer, 0, length) : null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, int length, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int value, int size);
}
