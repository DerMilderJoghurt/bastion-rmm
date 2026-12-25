using System.Globalization;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Eine Änderung an einem Gerät.</summary>
public sealed record DeviceChange(string Area, string Kind, string Name, string? Before = null, string? After = null);

/// <summary>Angaben zum Betriebssystem, wie sie vor und nach einem Inventar in der Datenbank stehen.</summary>
public sealed record SystemFacts(string Platform, string Description, string Version, string? Display, string? Build, string Hostname, string? Domain, int Cores);

/// <summary>
/// Änderungsverlauf (ab 0.68.7): vergleicht jeden neuen Stand mit dem vorigen und hält fest, was dazukam, wegfiel oder sich änderte.
/// Lieber einmal nichts melden als einen Ausfall beim Sammeln für eine Änderung halten.
/// </summary>
public static class DeviceChanges
{
    public const string Software = "software", Hardware = "hardware", Users = "users", Ip = "ip", Os = "os", BitLocker = "bitlocker";
    public const string Added = "add", Removed = "remove", Changed = "change";
    public static readonly IReadOnlyList<(string Key, string Label)> Areas = [(Software, "Software"), (Hardware, "Hardware"), (Users, "Benutzer"), (Ip, "IP-Adresse"), (Os, "Betriebssystem"), (BitLocker, "BitLocker")];

    /// <summary>„Software hinzugefügt“, für den Activity Feed am Gerät (ab 0.70.3).</summary>
    public static string Title(string area, string kind)
        => $"{Areas.FirstOrDefault(a => a.Key == area).Label ?? area} {kind switch { Added => "hinzugefügt", Removed => "entfernt", _ => "geändert" }}";

    /// <summary>„7-Zip: 23.01 → 24.08“.</summary>
    public static string Text(DeviceChangeEntity c) => (c.Before, c.After) switch
    {
        ({ Length: > 0 } before, { Length: > 0 } after) => $"{c.Name}: {before} → {after}",
        ({ Length: > 0 } before, _) => $"{c.Name}: {before}",
        (_, { Length: > 0 } after) => $"{c.Name}: {after}",
        _ => c.Name,
    };

    /// <summary>Mehr auf einmal gibt es nur bei einem Wechsel des Betriebssystems. Der Rest steht als Anzahl dabei.</summary>
    internal const int MaxAtOnce = 500;
    /// <summary>So viel auf einmal direkt nach einem Agent-Update heißt: Der neue Agent zählt anders, am Gerät ist nichts passiert.</summary>
    internal const int SuspiciousAfterUpdate = 30;
    /// <summary>Art, unter der die zuletzt bekannten IP-Adressen stehen. Ein getrenntes Netz löscht sie nicht.</summary>
    private const string IpKind = "changes.ip";

    // ---- Software ----
    internal static List<DeviceChange> CompareSoftware(IReadOnlyList<SoftwareDto> before, IReadOnlyList<SoftwareDto> after)
    {
        if (before.Count == 0 || after.Count == 0 || before.Count >= SoftwareStore.MaxEntries || after.Count >= SoftwareStore.MaxEntries) return [];
        // Ließ sich die Registrierung eines Benutzers einmal nicht laden, fehlen alle seine Programme zugleich.
        static Dictionary<string, int> PerUser(IReadOnlyList<SoftwareDto> list) => list.Where(s => s.User is not null).GroupBy(s => s.User!).ToDictionary(g => g.Key, g => g.Count());
        var (usersBefore, usersAfter) = (PerUser(before), PerUser(after));
        bool Vanished(string? user) => user is not null && (usersBefore.GetValueOrDefault(user) == 0 && usersAfter[user] > 1 || usersAfter.GetValueOrDefault(user) == 0 && usersBefore[user] > 1);

        static (string Name, string? Version, string? User) Key(SoftwareDto s) => (s.Name, s.Version, s.User);
        var old = before.Select(Key).ToHashSet();
        var now = after.Select(Key).ToHashSet();
        var gone = old.Where(k => !now.Contains(k) && !Vanished(k.User)).ToList();
        var come = now.Where(k => !old.Contains(k) && !Vanished(k.User)).ToList();

        var changes = new List<DeviceChange>();
        string Label((string Name, string? Version, string? User) k) => k.User is null ? k.Name : $"{k.Name} ({k.User})";
        // Die Version steht oft auch im Namen, deshalb zählt der Name ohne sie. Gleiche Namen zuerst, sonst kreuzen sich 32 und 64 Bit.
        foreach (var group in gone.Select(k => (New: false, Item: k)).Concat(come.Select(k => (New: true, Item: k))).GroupBy(x => (PackageTakeovers.KeyOf(x.Item.Name), x.Item.User)))
        {
            var left = group.Where(x => !x.New).Select(x => x.Item).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var item in group.Where(x => x.New).Select(x => x.Item).OrderBy(x => left.All(l => l.Name != x.Name)).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                var match = left.FindIndex(l => l.Name == item.Name);
                if (match < 0) match = left.Count > 0 ? 0 : -1;
                if (match < 0) { changes.Add(new(Software, Added, Label(item), After: item.Version)); continue; }
                var previous = left[match];
                left.RemoveAt(match);
                if (previous.Version != item.Version) changes.Add(new(Software, Changed, Label(item), previous.Version, item.Version));
            }
            changes.AddRange(left.Select(l => new DeviceChange(Software, Removed, Label(l), Before: l.Version)));
        }
        return changes.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Benutzer ----
    internal static List<DeviceChange> CompareUsers(LocalUsersDto before, LocalUsersDto after)
    {
        if (before.Mode != after.Mode || before.Domain != after.Domain || before.Users.Count == 0 || after.Users.Count == 0
            || before.Users.Count >= SoftwareStore.MaxUsers || after.Users.Count >= SoftwareStore.MaxUsers) return [];
        static Dictionary<string, LocalUserDto> Map(LocalUsersDto u) => u.Users.GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        static string Describe(LocalUserDto u) => (u.Admin ? "Administrator" : "Benutzer") + (u.Enabled ? "" : ", deaktiviert");
        var (old, now) = (Map(before), Map(after));
        var changes = new List<DeviceChange>();
        foreach (var (name, user) in now)
            if (!old.TryGetValue(name, out var previous)) changes.Add(new(Users, Added, name, After: Describe(user)));
            else if (Describe(previous) != Describe(user)) changes.Add(new(Users, Changed, name, Describe(previous), Describe(user)));
        changes.AddRange(old.Where(o => !now.ContainsKey(o.Key)).Select(o => new DeviceChange(Users, Removed, o.Key, Before: Describe(o.Value))));
        return changes;
    }

    // ---- Hardware ----
    internal static List<DeviceChange> CompareHardware(HardwareDto before, HardwareDto after)
    {
        var changes = new List<DeviceChange>();
        void Value(string name, string? old, string? now)
        {
            if (Text(old) is { } a && Text(now) is { } b && a != b) changes.Add(new(Hardware, Changed, name, a, b));
        }
        if (before.Firmware is { } f && after.Firmware is { } g)
        {
            Value("Prozessor", f.Cpu, g.Cpu);
            Value("BIOS", f.BiosVersion, g.BiosVersion);
            Value("Mainboard", Join(f.BoardVendor, f.BoardModel, f.BoardSerial), Join(g.BoardVendor, g.BoardModel, g.BoardSerial));
        }
        if (before.Memory is { Count: > 0 } m && after.Memory is { Count: > 0 } n)
            Parts("Arbeitsspeicher", m.Where(x => x.CapacityBytes > 0).Select(x => (x.Slot, Module(x))), n.Where(x => x.CapacityBytes > 0).Select(x => (x.Slot, Module(x))));
        if (Cards(before) is { Count: > 0 } c && Cards(after) is { Count: > 0 } d)
        {
            foreach (var name in d.Keys.Where(k => !c.ContainsKey(k))) changes.Add(new(Hardware, Added, "Grafikkarte", After: name));
            foreach (var name in c.Keys.Where(k => !d.ContainsKey(k))) changes.Add(new(Hardware, Removed, "Grafikkarte", Before: name));
            foreach (var name in d.Keys.Where(c.ContainsKey)) Value($"Treiber für {name}", c[name], d[name]);
        }
        return changes;

        void Parts(string label, IEnumerable<(string Slot, string Text)> old, IEnumerable<(string Slot, string Text)> now)
        {
            var a = old.GroupBy(x => x.Slot).ToDictionary(x => x.Key, x => x.First().Text);
            var b = now.GroupBy(x => x.Slot).ToDictionary(x => x.Key, x => x.First().Text);
            foreach (var slot in a.Keys.Union(b.Keys).Order(StringComparer.OrdinalIgnoreCase))
            {
                var (x, y) = (a.GetValueOrDefault(slot), b.GetValueOrDefault(slot));
                if (x != y) changes.Add(new(Hardware, x is null ? Added : y is null ? Removed : Changed, $"{label} {slot}".Trim(), x, y));
            }
        }
        static string Module(MemoryModuleDto x) => Join(Bytes(x.CapacityBytes), x.Type, x.Manufacturer, x.PartNumber)!;
        // Den Bildschirm einer RDP-Sitzung meldet Windows als eigene Grafikkarte.
        static Dictionary<string, string?> Cards(HardwareDto h) => (h.Gpus ?? []).Where(x => !x.Name.Contains("Remote", StringComparison.OrdinalIgnoreCase)).GroupBy(x => x.Name).ToDictionary(x => x.Key, x => x.First().Driver);
    }

    internal static List<DeviceChange> CompareDrives(IReadOnlyList<DriveDto> before, IReadOnlyList<DriveDto> after)
    {
        static Dictionary<string, DriveDto> Map(IReadOnlyList<DriveDto> list) => list.Where(d => d.Kind is null && d.Name.Length > 0 && d.TotalBytes > 0).GroupBy(d => d.Name).ToDictionary(g => g.Key, g => g.First());
        var (old, now) = (Map(before), Map(after));
        if (old.Count == 0 || now.Count == 0) return [];
        var changes = now.Where(d => !old.ContainsKey(d.Key)).Select(d => new DeviceChange(Hardware, Added, $"Laufwerk {d.Key}", After: Bytes(d.Value.TotalBytes)))
            .Concat(old.Where(d => !now.ContainsKey(d.Key)).Select(d => new DeviceChange(Hardware, Removed, $"Laufwerk {d.Key}", Before: Bytes(d.Value.TotalBytes)))).ToList();
        // Dateisysteme wie ZFS und btrfs ändern ihre Größe laufend ein wenig.
        changes.AddRange(now.Where(d => old.TryGetValue(d.Key, out var o) && Math.Abs(d.Value.TotalBytes - o.TotalBytes) > o.TotalBytes / 20)
            .Select(d => new DeviceChange(Hardware, Changed, $"Laufwerk {d.Key}", Bytes(old[d.Key].TotalBytes), Bytes(d.Value.TotalBytes))));
        return changes;
    }

    // ---- Betriebssystem ----
    internal static List<DeviceChange> CompareSystem(SystemFacts before, SystemFacts after)
    {
        var changes = new List<DeviceChange>();
        void Value(string area, string name, string? old, string? now)
        {
            if (Text(old) is { } a && Text(now) is { } b && a != b) changes.Add(new(area, Changed, name, a, b));
        }
        if (Text(before.Description) is null) return [];
        Value(Os, "Betriebssystem", Name(before), Name(after));
        if (after.Platform is "linux" or "freebsd") Value(Os, "Kernel", before.Version, after.Version);
        Value(Os, "Gerätename", before.Hostname, after.Hostname);
        Value(Os, "Domäne", before.Domain, after.Domain);
        if (before.Cores > 0 && after.Cores > 0) Value(Hardware, "Prozessorkerne", before.Cores.ToString(CultureInfo.InvariantCulture), after.Cores.ToString(CultureInfo.InvariantCulture));
        return changes;

        static string? Name(SystemFacts s) => s.Platform is "linux" or "freebsd" ? s.Description
            : Join(s.Description, s.Display is { Length: > 0 } d && !s.Description.Contains(d, StringComparison.OrdinalIgnoreCase) ? d : null, s.Build is { Length: > 0 } b ? $"(Build {b})" : null);
    }

    // ---- IP-Adressen ----
    /// <param name="known">Zuletzt bekannte Adressen je MAC-Adresse, dazu „public“. Wird fortgeschrieben.</param>
    internal static List<DeviceChange> CompareAddresses(Dictionary<string, string> known, IReadOnlyList<NetworkAdapterDto> adapters, string? publicIp)
    {
        var changes = new List<DeviceChange>();
        void Value(string key, string name, string now)
        {
            if (known.TryGetValue(key, out var old) && old != now) changes.Add(new(Ip, Changed, name, old, now));
            known[key] = now;
        }
        foreach (var n in adapters.Where(a => a.Up && !IsVirtual(a.Name)).DistinctBy(a => a.Mac).Take(16))
        {
            var addresses = n.IPv4.Where(ip => !ip.StartsWith("169.254.", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
            if (addresses.Count > 0) Value(n.Mac, n.Name, string.Join(", ", addresses));
        }
        if (publicIp is not null) Value("public", "Öffentliche IP", publicIp);
        return changes;
    }

    /// <summary>Netze von Containern und VMs. Der „Default Switch“ von Hyper-V bekommt bei jedem Start eine andere Adresse.</summary>
    private static bool IsVirtual(string name) => new[] { "docker", "veth", "br-", "virbr", "cni", "flannel", "tap", "fwbr", "fwpr", "vEthernet (Default Switch", "vEthernet (WSL", "bridge1" }.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    // ---- Speichern ----
    /// <summary>
    /// Speichert einen neuen Stand in einer Spalte des Geräts und schreibt mit, was sich gegenüber dem alten geändert hat. Die Zeile ist
    /// solange gesperrt, sonst würden Inventar und Live-Abfrage dieselbe Änderung doppelt festhalten.
    /// </summary>
    /// <param name="column">Fester Name der Spalte, nie eine Eingabe.</param>
    internal static async Task ReplaceAsync<T>(BastionDbContext db, Guid agentId, string column, Func<Task> save, T now, Func<T, T, List<DeviceChange>> compare, bool agentUpdated, DateTimeOffset at, CancellationToken ct) where T : class
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
#pragma warning disable EF1002 // Der Spaltenname kommt nur aus dem eigenen Code.
        var json = (await db.Database.SqlQueryRaw<string?>($"SELECT {column}::text AS \"Value\" FROM agents WHERE id = {{0}} FOR UPDATE", agentId).ToListAsync(ct)).FirstOrDefault();
#pragma warning restore EF1002
        await save();
        T? before = null;
        // Laufwerke stehen aus alter Zeit mit großen Anfangsbuchstaben in der Datenbank, der Rest mit kleinen.
        try { before = json is null ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); } catch (JsonException) { }
        if (before is not null) await AddAsync(db, agentId, compare(before, now), agentUpdated, at, ct);
        await transaction.CommitAsync(ct);
    }

    public static async Task AddressesAsync(BastionDbContext db, Guid agentId, IReadOnlyList<NetworkAdapterDto> adapters, string? publicIp, DateTimeOffset at, CancellationToken ct)
    {
        var json = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agentId && s.Kind == IpKind).Select(s => s.DataJson).FirstOrDefaultAsync(ct);
        Dictionary<string, string> known = [];
        try { if (json is not null) known = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []; } catch (JsonException) { }
        var before = new Dictionary<string, string>(known);
        var changes = CompareAddresses(known, adapters, publicIp);
        if (known.Count > 64) known = known.Where(k => k.Key == "public" || adapters.Any(a => a.Mac == k.Key)).ToDictionary();
        if (known.Count == before.Count && known.All(k => before.GetValueOrDefault(k.Key) == k.Value)) return;
        await SnapshotStore.SaveAsync(db, agentId, IpKind, JsonSerializer.Serialize(known), at, ct);
        await AddAsync(db, agentId, changes, false, at, ct);
    }

    public static async Task AddAsync(BastionDbContext db, Guid agentId, List<DeviceChange> changes, bool agentUpdated, DateTimeOffset at, CancellationToken ct)
    {
        if (changes.Count == 0 || agentUpdated && changes.Count > SuspiciousAfterUpdate) return;
        if (changes.Count > MaxAtOnce) changes = [.. changes.Take(MaxAtOnce), new(changes[0].Area, Changed, $"und {changes.Count - MaxAtOnce} weitere Änderungen")];
        Queue(db, agentId, changes, at);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
    }

    /// <summary>Merkt Änderungen zum Speichern vor, damit sie zusammen mit dem neuen Stand in die Datenbank kommen.</summary>
    internal static void Queue(BastionDbContext db, Guid agentId, IReadOnlyList<DeviceChange> changes, DateTimeOffset at)
        => db.DeviceChanges.AddRange(changes.Select(c => new DeviceChangeEntity
        {
            AgentId = agentId, AtUtc = at, Area = c.Area, Kind = c.Kind, Name = Clip(c.Name)!, Before = Clip(c.Before), After = Clip(c.After),
        }));


    private static string? Text(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string? Join(params string?[] parts) => Text(string.Join(' ', parts.Select(Text).OfType<string>()));
    private static string? Clip(string? s) => s is { Length: > 300 } ? s[..300] : s;
    private static string Bytes(long b) => Pages.IndexModel.FormatBytes(b);
}
