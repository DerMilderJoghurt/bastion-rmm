using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Bastion.Agent.Actions;

/// <summary>Was .NET an der Registrierung nicht anbietet: Rohdaten samt Typ, umbenennen und wann ein Schlüssel zuletzt geändert wurde.</summary>
[SupportedOSPlatform("windows")]
internal static class RegistryNative
{
    public static (int Type, byte[] Data) Raw(RegistryKey key, string name)
    {
        uint size = 0;
        Check(RegQueryValueExW(key.Handle, name, 0, out var type, null, ref size));
        for (var i = 0; i < 5; i++)
        {
            var data = new byte[size];
            var code = RegQueryValueExW(key.Handle, name, 0, out type, data, ref size);
            if (code == 234) continue; // ERROR_MORE_DATA: inzwischen gewachsen
            Check(code);
            return (type, size == data.Length ? data : data[..(int)size]);
        }
        throw new IOException("Der Wert ändert sich gerade ständig.");
    }

    public static void Write(RegistryKey key, string name, int type, byte[] data) => Check(RegSetValueExW(key.Handle, name, 0, type, data, (uint)data.Length));

    public static void Rename(RegistryKey parent, string name, string to) => Check(RegRenameKey(parent.Handle, name, to));

    public static DateTimeOffset? Changed(RegistryKey key)
        => RegQueryInfoKeyW(key.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out var time) == 0 && time > 0 ? DateTimeOffset.FromFileTime(time) : null;

    private static void Check(int code)
    {
        if (code == 5) throw new UnauthorizedAccessException();
        if (code != 0) throw new Win32Exception(code);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int RegQueryValueExW(SafeRegistryHandle key, string name, nint reserved, out int type, [Out] byte[]? data, ref uint size);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int RegSetValueExW(SafeRegistryHandle key, string name, int reserved, int type, byte[] data, uint size);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int RegRenameKey(SafeRegistryHandle key, string name, string to);
    [DllImport("advapi32.dll", ExactSpelling = true)] private static extern int RegQueryInfoKeyW(SafeRegistryHandle key, nint cls, nint clsSize, nint reserved, nint subKeys, nint maxSubKey, nint maxClass, nint values, nint maxName, nint maxValue, nint security, out long changed);
}
