using System.Numerics;

namespace Bastion.Server.Vulnerabilities;

/// <summary>Vergleicht Versionen so, wie es das jeweilige System tut: dpkg, rpm, apk (Alpine), pkg (FreeBSD) und alles andere.</summary>
public static class VersionOrder
{
    public const string General = "", Dpkg = "dpkg", Rpm = "rpm", Apk = "apk", Pkg = "pkg";

    public static int Compare(string scheme, string a, string b) => scheme switch { Dpkg => CompareDpkg(a, b), Rpm => CompareRpm(a, b), Apk => CompareApk(a, b), Pkg => ComparePkg(a, b), _ => CompareGeneral(a, b) };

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

    // ---- apk: 1.2.3a_rc1-r2. Zahlen, höchstens ein Buchstabe, Zusätze und die Fassung des Pakets ----
    private static readonly string[] ApkSuffixes = ["alpha", "beta", "pre", "rc", "", "cvs", "svn", "git", "hg", "p"];

    private static int CompareApk(string a, string b)
    {
        static (string[] Numbers, string Letter, List<(int Kind, BigInteger Number)> Suffixes, BigInteger Release) Read(string v)
        {
            v = v.Trim();
            var release = BigInteger.MinusOne;
            if (v.LastIndexOf("-r", StringComparison.Ordinal) is > 0 and var r && v[(r + 2)..] is { Length: > 0 } n && n.All(char.IsAsciiDigit)) (release, v) = (Big(n), v[..r]);
            // Hinter „~“ steht nur, aus welchem Stand der Quellen gebaut wurde.
            v = v.Split('~')[0];
            var parts = v.Split('_');
            var letter = parts[0].Length > 0 && char.IsAsciiLetter(parts[0][^1]) ? parts[0][^1..] : "";
            return (parts[0][..^letter.Length].Split('.'), letter, parts.Skip(1).Select(s => (Array.IndexOf(ApkSuffixes, s.TrimEnd("0123456789".ToCharArray())) - 4, Big(s.TrimStart("abcdefghijklmnopqrstuvwxyz".ToCharArray())))).ToList(), release);
        }
        var (x, y) = (Read(a), Read(b));
        for (var i = 0; i < Math.Max(x.Numbers.Length, y.Numbers.Length); i++)
        {
            if (i >= x.Numbers.Length) return -1;
            if (i >= y.Numbers.Length) return 1;
            var (m, n) = (x.Numbers[i], y.Numbers[i]);
            // Eine führende Null macht aus der Zahl einen Nachkommateil: 1.05 kommt vor 1.1.
            var c = i > 0 && (m.StartsWith('0') || n.StartsWith('0')) ? Math.Sign(string.CompareOrdinal(m, n)) : Big(m).CompareTo(Big(n));
            if (c != 0) return c;
        }
        if (string.CompareOrdinal(x.Letter, y.Letter) is var l and not 0) return Math.Sign(l);
        for (var i = 0; i < Math.Max(x.Suffixes.Count, y.Suffixes.Count); i++)
        {
            var c = x.Suffixes.ElementAtOrDefault(i).CompareTo(y.Suffixes.ElementAtOrDefault(i));
            if (c != 0) return c;
        }
        return x.Release.CompareTo(y.Release);
    }

    private static BigInteger Big(string digits) => BigInteger.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : BigInteger.Zero;

    // ---- pkg von FreeBSD: Version_Revision,Epoche ----
    private static int ComparePkg(string a, string b)
    {
        static (string Version, BigInteger Revision, BigInteger Epoch) Read(string v)
        {
            v = v.Trim();
            var (epoch, revision) = (BigInteger.Zero, BigInteger.Zero);
            if (v.LastIndexOf(',') is >= 0 and var e) (epoch, v) = (Big(v[(e + 1)..]), v[..e]);
            if (v.LastIndexOf('_') is >= 0 and var r) (revision, v) = (Big(v[(r + 1)..]), v[..r]);
            return (v.ToLowerInvariant(), revision, epoch);
        }
        var (x, y) = (Read(a), Read(b));
        if (x.Epoch != y.Epoch) return x.Epoch.CompareTo(y.Epoch);
        int i = 0, j = 0;
        while (x.Version != y.Version && (i < x.Version.Length || j < y.Version.Length))
        {
            var c = PkgPart(x.Version, ref i).CompareTo(PkgPart(y.Version, ref j));
            if (c != 0) return c;
        }
        return x.Revision.CompareTo(y.Revision);
    }

    /// <summary>Wörter, die für einen Stand vor oder nach der fertigen Version stehen. Andere zählen nur mit ihrem ersten Buchstaben.</summary>
    private static readonly Dictionary<string, int> PkgStages = new() { ["pl"] = 0, ["alpha"] = 1, ["beta"] = 2, ["pre"] = 16, ["rc"] = 18 };

    /// <summary>Ein Abschnitt: Zahl, Buchstabe und die Zahl dahinter. Fehlt er ganz, zählt er wie 0.</summary>
    private static (BigInteger Number, int Letter, BigInteger Patch) PkgPart(string v, ref int at)
    {
        if (at >= v.Length) return default;
        static BigInteger Digits(string v, ref int at)
        {
            var from = at;
            while (at < v.Length && char.IsAsciiDigit(v[at])) at++;
            return Big(v[from..at]);
        }
        var stage = !char.IsAsciiDigit(v[at]);
        var number = stage ? BigInteger.MinusOne : Digits(v, ref at);
        var (letter, patch) = (0, BigInteger.Zero);
        if (at < v.Length && char.IsAsciiLetter(v[at]))
        {
            var end = at;
            while (end < v.Length && char.IsAsciiLetter(v[end])) end++;
            var word = PkgStages.TryGetValue(v[at..end], out var known);
            // Steht das Wort hinter einer Zahl (1.0rc1), beginnt damit ein neuer Abschnitt.
            if (word && !stage) return (number, 0, 0);
            (letter, at) = (word ? known : v[at] - 'a' + 1, end);
            patch = at < v.Length && char.IsAsciiDigit(v[at]) ? Digits(v, ref at) : BigInteger.MinusOne;
        }
        while (at < v.Length && !char.IsAsciiLetterOrDigit(v[at])) at++;
        return (number, letter, patch);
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
