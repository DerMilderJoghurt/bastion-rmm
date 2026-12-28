using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>Baut aus den Zeilen von <see cref="AdScripts.Objects"/> den Baum mit Gruppen, Zustand und Admin-Konten.</summary>
internal static partial class AdObjectList
{
    // userAccountControl
    private const int AccountDisabled = 0x2, PasswordNotRequired = 0x20, PasswordNeverExpires = 0x10000, ServerTrust = 0x2000, PartialSecrets = 0x4000000;
    // msDS-User-Account-Control-Computed
    private const int ComputedLockout = 0x10;
    private const int Aes = 0x18;

    /// <summary>Gruppen, deren Mitglieder die Domäne übernehmen können. 5xx gehören zur Domäne, 54x und 55x zu „Builtin“.</summary>
    internal static readonly HashSet<long> PowerfulGroups = [512, 516, 517, 518, 519, 520, 521, 526, 527, 544, 548, 549, 550, 551, 552];
    /// <summary>Dasselbe für Gruppen ohne feste Nummer.</summary>
    internal static readonly HashSet<string> PowerfulNames = new(StringComparer.OrdinalIgnoreCase) { "DnsAdmins", "Organization Management", "Exchange Trusted Subsystem", "Exchange Windows Permissions" };
    /// <summary>Konten, mit denen Entra Connect alle Kennwort-Hashes lesen darf.</summary>
    [GeneratedRegex(@"^(MSOL_[0-9a-f]{12}|AAD_[0-9a-f]{12}|ADToAADSyncServiceAccount\$|pGMSA_[0-9a-f]+\$?)$", RegexOptions.IgnoreCase)] internal static partial Regex SyncAccount();

    [GeneratedRegex(@"\[LDAP://cn=\{([0-9a-f-]{36})\},[^;\]]*;(\d+)\]", RegexOptions.IgnoreCase)] private static partial Regex PolicyLink();

    private sealed class Raw
    {
        public required string[] F;
        public required string Dn;
        public string Kind = "";
        public string Get(string name) => F[Index[name]];
    }

    private static readonly Dictionary<string, int> Index = AdScripts.ObjectProperties.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i + 1);

    /// <summary>Verknüpfungen in der Reihenfolge der Verwaltung: Nummer 1 gilt am stärksten und steht im Attribut zuletzt.</summary>
    internal static List<AdLinkedPolicyDto> Links(string? text)
        => string.IsNullOrWhiteSpace(text) ? [] : [.. PolicyLink().Matches(text).Reverse().Select(m => { var o = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture); return new AdLinkedPolicyDto(m.Groups[1].Value.ToLowerInvariant(), (o & 1) == 0, (o & 2) != 0); })];

    public static AdObjectsDto? Build(IEnumerable<string> lines, DateTimeOffset now)
    {
        var (root, total) = ("", 0);
        var all = new List<Raw>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var f = line.TrimEnd('\r').Split('\t');
            switch (f[0])
            {
                case "R" when f.Length > 1: root = f[1]; break;
                case "T" when f.Length > 1: int.TryParse(f[1], out total); break;
                case "K" when f.Length > 1: keys.Add(DistinguishedName.Parent(f[1])); break;
                case "O" when f.Length == AdScripts.ObjectProperties.Length + 1: all.Add(new() { F = [.. f.Select(x => CleanText.Of(x) ?? "")], Dn = CleanText.Of(f[Index["distinguishedname"]]) ?? "" }); break;
            }
        }
        if (root.Length == 0) return null;
        foreach (var r in all) r.Kind = KindOf(r.Get("objectclass").Split(AdScripts.ValueSeparator));
        // Unter „System“ liegen nur Einstellungen von Windows, in den Kinderordnern von Computern und Benutzern nichts zum Verwalten.
        var system = "CN=System," + root;
        var byDn = all.Where(r => r.Kind.Length > 0 && r.Dn.Length > 0 && !r.Dn.EndsWith("," + system, StringComparison.OrdinalIgnoreCase)).GroupBy(r => r.Dn, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var ordered = new List<Raw>();
        var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var children = byDn.Values.Where(r => r.Kind != AdObjectKinds.Domain).ToLookup(r => DistinguishedName.Parent(r.Dn), StringComparer.OrdinalIgnoreCase);
        if (!byDn.TryGetValue(root, out var top)) return null;
        var open = new Stack<Raw>([top]);
        while (open.TryPop(out var r))
        {
            at[r.Dn] = ordered.Count;
            ordered.Add(r);
            if (AdObjectKinds.Folder(r.Kind)) foreach (var c in children[r.Dn].OrderByDescending(c => c.Get("name"), StringComparer.OrdinalIgnoreCase)) open.Push(c);
        }

        long Rid(Raw r) => SidRid(r.Get("objectsid"));
        var groupByRid = ordered.Select((r, i) => (r, i)).Where(x => x.r.Kind == AdObjectKinds.Group).GroupBy(x => Rid(x.r)).ToDictionary(g => g.Key, g => g.First().i);
        var groups = new List<int>[ordered.Count];
        for (var i = 0; i < ordered.Count; i++)
        {
            groups[i] = [];
            if (Number(ordered[i].Get("primarygroupid")) is > 0 and var primary && groupByRid.TryGetValue(primary, out var main)) groups[i].Add(main);
            foreach (var dn in ordered[i].Get("memberof").Split(AdScripts.ValueSeparator, StringSplitOptions.RemoveEmptyEntries))
                if (at.TryGetValue(dn, out var g) && ordered[g].Kind == AdObjectKinds.Group && !groups[i].Contains(g)) groups[i].Add(g);
        }
        var admin = Powerful(ordered.Count, i => groups[i], i => ordered[i].Kind == AdObjectKinds.Group ? PowerfulGroups.Contains(Rid(ordered[i])) || PowerfulNames.Contains(ordered[i].Get("samaccountname"))
            : ordered[i].Kind is AdObjectKinds.User or AdObjectKinds.Managed && (Rid(ordered[i]) is 500 or 502 || SyncAccount().IsMatch(ordered[i].Get("samaccountname"))));
        // Die Gruppe 521 legt Windows an, sobald die Domäne AES kann. Ältere Kennwörter haben keine AES-Schlüssel (Beschreibung von Microsoft).
        var aesSince = ordered.Where(r => r.Kind == AdObjectKinds.Group && Rid(r) == 521).Select(r => FileTime(r.Get("whencreated"))).FirstOrDefault();

        var items = ordered.Select((r, i) => Convert(r, i == 0 ? -1 : at[DistinguishedName.Parent(r.Dn)], Rid(r), groups[i], admin[i], keys.Contains(r.Dn), aesSince, now)).ToList();
        return new(root, items, Math.Max(total, items.Count));
    }

    /// <summary>Wer selbst mächtig ist oder über seine Gruppen, auch über mehrere Stufen.</summary>
    internal static bool[] Powerful(int count, Func<int, IReadOnlyList<int>> groupsOf, Func<int, bool> self)
    {
        var state = new bool?[count];
        bool Of(int i, HashSet<int> path)
        {
            if (state[i] is { } known) return known;
            if (self(i)) return (state[i] = true).Value;
            // Gruppen dürfen sich im Kreis enthalten.
            if (!path.Add(i)) return false;
            var found = groupsOf(i).Any(g => Of(g, path));
            path.Remove(i);
            if (found || path.Count == 0) state[i] = found;
            return found;
        }
        return [.. Enumerable.Range(0, count).Select(i => Of(i, []))];
    }

    private static AdObjectDto Convert(Raw r, int parent, long rid, List<int> groups, bool admin, bool key, long aesSince, DateTimeOffset now)
    {
        var uac = (int)Number(r.Get("useraccountcontrol"));
        var account = r.Kind is AdObjectKinds.User or AdObjectKinds.Computer or AdObjectKinds.Managed;
        var set = FileTime(r.Get("pwdlastset"));
        var never = account && (uac & PasswordNeverExpires) != 0;
        var flags = AdFlags.None;
        void Add(bool on, AdFlags f) { if (on) flags |= f; }
        Add(account && (uac & AccountDisabled) != 0, AdFlags.Disabled);
        Add(r.Kind == AdObjectKinds.User && ((int)Number(r.Get("msds-user-account-control-computed")) & ComputedLockout) != 0, AdFlags.Locked);
        Add(never && r.Kind == AdObjectKinds.User, AdFlags.NeverExpires);
        Add(r.Kind == AdObjectKinds.User && !never && r.Get("pwdlastset") == "0", AdFlags.MustChange);
        Add(r.Kind == AdObjectKinds.User && (uac & PasswordNotRequired) != 0, AdFlags.NoPassword);
        var types = Number(r.Get("msds-supportedencryptiontypes"));
        Add(account && (uac & AccountDisabled) == 0 && (types != 0 && (types & Aes) == 0 || r.Kind == AdObjectKinds.User && set > 0 && aesSince > 0 && set < aesSince), AdFlags.NoAes);
        Add(r.Get("showinadvancedviewonly").Equals("True", StringComparison.OrdinalIgnoreCase), AdFlags.Hidden);
        Add(r.Get("iscriticalsystemobject").Equals("True", StringComparison.OrdinalIgnoreCase) || r.Kind == AdObjectKinds.Domain, AdFlags.System);
        Add(admin, AdFlags.Admin);
        Add(key, AdFlags.BitLocker);
        Add(r.Kind == AdObjectKinds.Group && Number(r.Get("grouptype")) > 0, AdFlags.Distribution);
        Add(r.Get("gpoptions") == "1", AdFlags.BlocksPolicies);
        Add(r.Kind == AdObjectKinds.Computer && (uac & (ServerTrust | PartialSecrets)) != 0, AdFlags.Controller);
        Add(r.Kind == AdObjectKinds.User && r.Get("serviceprincipalname").Length > 0 && rid != 502, AdFlags.Service);
        var ends = FileTime(r.Get("msds-userpasswordexpirytimecomputed"));
        var scope = r.Kind != AdObjectKinds.Group ? null : ((int)Number(r.Get("grouptype")) & 0xF) switch { var t when (t & 2) != 0 => "global", var t when (t & 8) != 0 => "universal", _ => "local" };
        var name = r.Kind == AdObjectKinds.Foreign ? r.Get("name") : DistinguishedName.Value(DistinguishedName.Split(r.Dn)[0]);
        if (parent < 0) name = DistinguishedName.Path(r.Dn);
        var sam = Text(r.Get("samaccountname"));
        var display = Text(r.Get("displayname"));
        return new(GuidOf(r.Get("objectguid")), r.Kind, parent, name, sam == name ? null : sam, display == name ? null : display, Text(r.Get("userprincipalname")), Clip(Text(r.Get("description")), 300), Text(r.Get("mail")), flags, rid,
            groups.Count > 0 ? groups : null, FileTime(r.Get("whencreated")), Math.Max(FileTime(r.Get("lastlogontimestamp")), FileTime(r.Get("lastlogon"))), account ? set : 0,
            r.Kind == AdObjectKinds.User && !never ? ends : 0, account ? FileTime(r.Get("accountexpires")) : 0, (flags & AdFlags.Locked) != 0 ? FileTime(r.Get("lockouttime")) : 0, scope,
            Text(r.Get("operatingsystem")), Text(r.Get("dnshostname")), Text(r.Get("department")), Links(r.Get("gplink")) is { Count: > 0 } links ? links : null);
    }

    internal static string KindOf(string[] classes)
    {
        bool Has(string c) => classes.Contains(c, StringComparer.OrdinalIgnoreCase);
        if (Has("domainDNS")) return AdObjectKinds.Domain;
        if (Has("organizationalUnit")) return AdObjectKinds.Unit;
        if (Has("msDS-GroupManagedServiceAccount") || Has("msDS-ManagedServiceAccount") || Has("msDS-DelegatedManagedServiceAccount")) return AdObjectKinds.Managed;
        if (Has("computer")) return AdObjectKinds.Computer;
        if (Has("user") || Has("inetOrgPerson")) return AdObjectKinds.User;
        if (Has("group")) return AdObjectKinds.Group;
        if (Has("contact")) return AdObjectKinds.Contact;
        if (Has("foreignSecurityPrincipal")) return AdObjectKinds.Foreign;
        if (Has("groupPolicyContainer")) return "";
        return Has("container") || Has("builtinDomain") || Has("lostAndFound") ? AdObjectKinds.Container : "";
    }

    private static string? Text(string s) => s.Trim() is { Length: > 0 } t ? t : null;
    private static string? Clip(string? s, int max) => s is { } t && t.Length > max ? t[..max] : s;
    internal static long Number(string s) => long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>FILETIME als Sekunden seit 1970. 0 und der größte Wert heißen „nie“.</summary>
    internal static long FileTime(string s)
    {
        var ticks = Number(s);
        return ticks <= 116444736000000000 || ticks > 2650467743990000000 ? 0 : (ticks - 116444736000000000) / 10_000_000;
    }

    internal static string GuidOf(string base64) { try { return new Guid(System.Convert.FromBase64String(base64)).ToString("N"); } catch (Exception ex) when (ex is FormatException or ArgumentException) { return ""; } }

    /// <summary>Letzter Teil einer SID.</summary>
    internal static long SidRid(string base64)
    {
        try { var b = System.Convert.FromBase64String(base64); return b.Length < 12 ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(b.Length - 4)); }
        catch (FormatException) { return 0; }
    }
}
