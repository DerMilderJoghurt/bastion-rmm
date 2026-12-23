using System.IO.Compression;

namespace Bastion.Server.Discovery;

/// <summary>Hersteller zu einer MAC-Adresse. Die Liste stammt von der IEEE (Paket oui-data) und liegt im Programm: Bastion fragt dafür nirgends an.</summary>
public static class MacVendors
{
    /// <summary>Vergeben virtuelle Maschinen und Container selbst, stehen deshalb nicht in der Liste.</summary>
    private const string QemuPrefix = "525400";
    private const int LongestPrefix = 9;

    private static readonly Lazy<Dictionary<string, string>> List = new(Load);

    /// <summary>Selbst gewürfelte Adresse, wie Handys und neue PCs sie im WLAN benutzen. Sie sagt nichts über den Hersteller.</summary>
    public static bool IsRandom(string mac) => mac.Length > 1 && Digit(mac[1]) is { } d && (d & 2) != 0 && !Plain(mac).StartsWith(QemuPrefix, StringComparison.Ordinal);

    public static string? Find(string? mac)
    {
        if (mac is null || Plain(mac) is not { Length: 12 } plain) return null;
        if (plain.StartsWith(QemuPrefix, StringComparison.Ordinal)) return "QEMU/KVM";
        if (IsRandom(mac)) return null;
        // Kleinere Bereiche sind Teile der großen, darum der längste Anfang zuerst.
        foreach (var length in (int[])[LongestPrefix, 7, 6])
            if (List.Value.TryGetValue(plain[..length], out var name)) return name;
        return null;
    }

    private static string Plain(string mac) => mac.Replace(":", "").Replace("-", "").ToUpperInvariant();
    private static int? Digit(char c) => char.IsAsciiHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : null;

    /// <summary>Eine Zeile je Hersteller: Name, Tabulator, seine Anfänge durch Leerzeichen getrennt.</summary>
    private static Dictionary<string, string> Load()
    {
        var list = new Dictionary<string, string>(60_000);
        using var file = typeof(MacVendors).Assembly.GetManifestResourceStream("vendors.txt.gz")!;
        using var reader = new StreamReader(new GZipStream(file, CompressionMode.Decompress));
        while (reader.ReadLine() is { } line)
            if (line.Split('\t') is [var name, var prefixes])
                foreach (var p in prefixes.Split(' ')) list[p] = name;
        return list;
    }
}
