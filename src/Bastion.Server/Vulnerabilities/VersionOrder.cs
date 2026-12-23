using System.Numerics;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Vergleicht Versionen so, wie es das jeweilige System tut: dpkg, rpm und alles andere.</summary>
public static class VersionOrder
{
    public const string General = "", Dpkg = "dpkg", Rpm = "rpm";

    public static int Compare(string scheme, string a, string b) => scheme switch { Dpkg => CompareDpkg(a, b), Rpm => CompareRpm(a, b), _ => CompareGeneral(a, b) };

    // ---- Debian-Policy 5.6.12: Epoche:Version-Revision, „~“ kommt vor allem anderen ----
    private static (long Epoch, string Version, string Release) Split(string v)
    {
        v = v.Trim();
        var colon = v.IndexOf(':');
        var epoch = colon > 0 && long.TryParse(v.AsSpan(0, colon), out var e) ? e : 0;
        if (colon >= 0) v = v[(colon + 1)..];
        var dash = v.LastIndexOf('-');
        return dash < 0 ? (epoch, v, "") : (epoch, v[..dash], v[(dash + 1)..]);
    }

    private static int CompareDpkg(string a, string b)
    {
        var (x, y) = (Split(a), Split(b));
        if (x.Epoch != y.Epoch) return x.Epoch.CompareTo(y.Epoch);
        var c = DpkgPart(x.Version, y.Version);
        return c != 0 ? c : DpkgPart(x.Release, y.Release);
    }

    private static int DpkgPart(string a, string b)
    {
        static int Rank(string s, int i) => i >= s.Length || char.IsAsciiDigit(s[i]) ? 0 : s[i] == '~' ? -1 : char.IsAsciiLetter(s[i]) ? s[i] : s[i] + 256;
        int i = 0, j = 0;
        while (i < a.Length || j < b.Length)
        {
            while (i < a.Length && !char.IsAsciiDigit(a[i]) || j < b.Length && !char.IsAsciiDigit(b[j]))
            {
                var c = Rank(a, i).CompareTo(Rank(b, j));
                if (c != 0) return c;
                i++; j++;
            }
            var d = Digits(a, ref i, b, ref j);
            if (d != 0) return d;
        }
        return 0;
    }

    private static int Digits(string a, ref int i, string b, ref int j)
    {
        while (i < a.Length && a[i] == '0') i++;
        while (j < b.Length && b[j] == '0') j++;
        int si = i, sj = j;
        while (i < a.Length && char.IsAsciiDigit(a[i])) i++;
        while (j < b.Length && char.IsAsciiDigit(b[j])) j++;
        return i - si != j - sj ? (i - si).CompareTo(j - sj) : Math.Sign(string.CompareOrdinal(a, si, b, sj, i - si));
    }

    // ---- rpmvercmp ----
    private static int CompareRpm(string a, string b)
    {
        var (x, y) = (Split(a), Split(b));
        if (x.Epoch != y.Epoch) return x.Epoch.CompareTo(y.Epoch);
        var c = RpmPart(x.Version, y.Version);
        return c != 0 || x.Release.Length == 0 || y.Release.Length == 0 ? c : RpmPart(x.Release, y.Release);
    }

    private static int RpmPart(string a, string b)
    {
        int i = 0, j = 0;
        static bool Skip(char c) => !char.IsAsciiLetterOrDigit(c) && c is not ('~' or '^');
        while (true)
        {
            while (i < a.Length && Skip(a[i])) i++;
            while (j < b.Length && Skip(b[j])) j++;
            bool ta = i < a.Length && a[i] == '~', tb = j < b.Length && b[j] == '~';
            if (ta || tb) { if (ta && tb) { i++; j++; continue; } return ta ? -1 : 1; }
            bool ca = i < a.Length && a[i] == '^', cb = j < b.Length && b[j] == '^';
            if (ca || cb)
            {
                if (ca && cb) { i++; j++; continue; }
                return ca ? j >= b.Length ? 1 : -1 : i >= a.Length ? -1 : 1;
            }
            if (i >= a.Length || j >= b.Length) return (i < a.Length).CompareTo(j < b.Length);
            var number = char.IsAsciiDigit(a[i]);
            if (number != char.IsAsciiDigit(b[j])) return number ? 1 : -1;
            if (number)
            {
                var d = Digits(a, ref i, b, ref j);
                if (d != 0) return d;
                continue;
            }
            int si = i, sj = j;
            while (i < a.Length && char.IsAsciiLetter(a[i])) i++;
            while (j < b.Length && char.IsAsciiLetter(b[j])) j++;
            var c = string.CompareOrdinal(a[si..i], b[sj..j]);
            if (c != 0) return Math.Sign(c);
        }
    }

    // ---- Übrige Programme: Zahlen zählen als Zahlen, 1.0 = 1.0.0, 1.0-rc1 < 1.0 < 1.0b ----
    private static readonly string[] Before = ["alpha", "beta", "rc", "pre", "preview", "dev", "snapshot", "canary", "nightly", "insider"];

    private static int CompareGeneral(string a, string b)
    {
        var (x, y) = (Parts(a), Parts(b));
        for (var i = 0; i < Math.Max(x.Count, y.Count); i++)
        {
            var c = Part(x.ElementAtOrDefault(i), y.ElementAtOrDefault(i));
            if (c != 0) return c;
        }
        return 0;
    }

    private static int Part(string? a, string? b)
    {
        static bool Number(string? s) => s is null || char.IsAsciiDigit(s[0]);
        static int Rank(string? s) => s is null ? 0 : Before.Contains(s) ? -1 : 1;
        if (Number(a) && Number(b)) return BigInteger.Parse(a ?? "0", System.Globalization.CultureInfo.InvariantCulture).CompareTo(BigInteger.Parse(b ?? "0", System.Globalization.CultureInfo.InvariantCulture));
        if (Number(a)) return a is null || Rank(b) < 0 ? -Rank(b) : 1;
        if (Number(b)) return b is null || Rank(a) < 0 ? Rank(a) : -1;
        return Rank(a) != Rank(b) ? Rank(a).CompareTo(Rank(b)) : Math.Sign(string.CompareOrdinal(a, b));
    }

    private static List<string> Parts(string v)
    {
        var parts = new List<string>();
        v = v.Trim().ToLowerInvariant();
        var plus = v.IndexOfAny(['+', '(', ' ']);
        if (plus > 0) v = v[..plus];
        if (v.Length > 1 && v[0] == 'v' && char.IsAsciiDigit(v[1])) v = v[1..];
        for (var i = 0; i < v.Length && parts.Count < 24;)
        {
            if (!char.IsAsciiLetterOrDigit(v[i])) { i++; continue; }
            var from = i;
            var digit = char.IsAsciiDigit(v[i]);
            while (i < v.Length && i - from < 40 && (digit ? char.IsAsciiDigit(v[i]) : char.IsAsciiLetter(v[i]))) i++;
            parts.Add(v[from..i]);
        }
        return parts;
    }
}
