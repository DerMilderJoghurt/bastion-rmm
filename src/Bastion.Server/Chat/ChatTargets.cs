using System.Collections.Concurrent;
using System.Diagnostics;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Data;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Search;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Chat;

/// <summary>Jemand an einem Gerät, mit dem sich ein Chat beginnen lässt. Zeiten in Millisekunden.</summary>
/// <param name="State">active, locked, disconnected, empty (an, aber niemand angemeldet), online (Anmeldung nicht bekannt) oder offline.</param>
/// <param name="Since">Seit wann das Gerät offline ist.</param>
/// <param name="Why">Warum die Zeile dabei ist, wenn man es ihr nicht ansieht: „Tag: Kasse“.</param>
/// <param name="Chat">Unterhaltung, die es mit diesem Benutzer schon gibt.</param>
/// <param name="Running">Sie ist noch offen.</param>
/// <param name="FileMb">So groß darf eine Datei an dieses Gerät sein.</param>
/// <param name="Group">here (sitzt davor), away (gerade nicht da) oder more (nur über einen Ansprechpartner gefunden).</param>
public sealed record ChatTarget(Guid Device, [property: AsIs] string Hostname, [property: AsIs] string Account, [property: AsIs] string Name, [property: AsIs] string? Customer, [property: AsIs] string? Site,
    [property: AsIs] string State, long? Since, bool Online, [property: AsIs] string? Why, Guid? Chat, bool Running, [property: AsIs] string Group, int FileMb);

public sealed record ChatTargetContact([property: AsIs] string Name, [property: AsIs] string Position, [property: AsIs] string Phone, [property: AsIs] string Mobile, [property: AsIs] string? Customer, [property: AsIs] string? Site);

/// <summary>Ein Gerät, an dem kein Chat geht, und der Grund.</summary>
/// <param name="Disabled">Nur die Einstellung ist aus.</param>
public sealed record ChatTargetOff(Guid Device, [property: AsIs] string Hostname, [property: AsIs] string? Customer, [property: AsIs] string? Site, string Reason, bool Disabled);

public sealed record ChatTargetPlace(Guid Id, [property: AsIs] string Name, Guid? Customer = null, [property: AsIs] string? CustomerName = null);

/// <param name="Total">Alle Treffer, auch die, die nicht mehr in <paramref name="Rows"/> passen.</param>
/// <param name="More">Überschrift der Gruppe „more“.</param>
public sealed record ChatTargetList(IReadOnlyList<ChatTarget> Rows, int Total, string? More, IReadOnlyList<ChatTargetContact> Contacts, IReadOnlyList<ChatTargetOff> Off, int OffTotal,
    IReadOnlyList<ChatTargetPlace>? Customers = null, IReadOnlyList<ChatTargetPlace>? Sites = null);

/// <summary>Auswahl für „Neuer Chat“ (ab 0.98.0): Wen gibt es an welchem Gerät, und wen meint die Suche?</summary>
public sealed class ChatTargets(ChatRules rules, AgentConnectionTracker tracker, TimeProvider time, ILogger<ChatTargets> logger)
{
    internal const string SwitchedOff = "Der Chat ist für dieses Gerät ausgeschaltet.";
    public const int MaxRows = 100, MaxOff = 50, MaxContacts = 5;
    private static readonly TimeSpan NamesFor = TimeSpan.FromMinutes(10);

    internal sealed record Person(string Account, string Name, string State, Guid? Chat = null, bool Running = false);

    /// <param name="Shown">Steht sichtbar in der Zeile und braucht deshalb keine Erklärung.</param>
    /// <param name="Hidden">Weitere Angaben mit ihrer Bezeichnung.</param>
    /// <param name="Off">Grund, warum hier kein Chat geht.</param>
    internal sealed record Device(Guid Id, string Hostname, Guid? CustomerId, string? Customer, Guid? SiteId, string? Site, bool Online, DateTimeOffset? Seen, IReadOnlyList<Person> People, string? Off = null,
        IReadOnlyList<string>? Tags = null, string Notes = "", string Kind = "", IReadOnlyList<(string Label, string? Text)>? Hidden = null, int FileMb = ChatRule.DefaultFileMb)
    {
        public IEnumerable<string?> Shown => [Hostname, Customer, Site];
    }

    internal sealed record Contact(string Name, string Position, string Email, string Phone, string Mobile, Guid CustomerId, string? Customer, Guid? SiteId, string? Site);

    // ---- Suchen ----

    /// <param name="onlyHere">Nur wer gerade davor sitzt.</param>
    internal static ChatTargetList Match(string text, IReadOnlyList<SearchWord> words, IReadOnlyList<Device> devices, IReadOnlyList<Contact> contacts, bool onlyHere)
    {
        var known = FindContacts(text, words, contacts);
        List<(ChatTarget Row, int Score, bool Admin)> rows = [];
        List<ChatTargetOff> off = [];
        foreach (var d in devices)
        {
            var near = known.Where(c => c.CustomerId == d.CustomerId && (c.SiteId is null || c.SiteId == d.SiteId)).ToList();
            if (d.Off is not null)
            {
                if (words.All(w => Reason(d, null, w) is not null)) off.Add(new(d.Id, d.Hostname, d.Customer, d.Site, d.Off, d.Off == SwitchedOff));
                continue;
            }
            foreach (var p in d.People)
            {
                var reasons = words.Select(w => Reason(d, p, w)).ToList();
                var hit = reasons.TrueForAll(r => r is not null);
                var same = near.Exists(c => SameName(c.Name, p));
                if (!hit && near.Count == 0) continue;
                var here = p.State is SessionStates.Active or SessionStates.Locked;
                if (onlyHere && !here) continue;
                // Jeder Grund für sich: Ein Tag oder eine Notiz darf selbst „ · “ enthalten.
                var why = same ? Texts.Say("Name passt zum Ansprechpartner") : hit ? string.Join(" · ", reasons.Where(r => r is { Length: > 0 }).Distinct().Select(Texts.Say)) : "";
                rows.Add((new(d.Id, d.Hostname, p.Account, p.Name, d.Customer, d.Site, p.State, p.State == "offline" ? d.Seen?.ToUnixTimeMilliseconds() : null, d.Online, why.Length > 0 ? why : null, p.Chat, p.Running, hit || same ? here ? "here" : "away" : "more", d.FileMb),
                    same ? 0 : hit && words.All(w => SearchWords.Finds($"{p.Name}\n{ChatViews.ShortName(p.Account)}\n{d.Hostname}", w.Text)) ? 1 : 2, IsAdmin(p.Account)));
            }
        }
        // Passt niemand direkt, sind die Geräte am Ort des Ansprechpartners das Ergebnis und kein Anhang.
        if (rows.TrueForAll(r => r.Row.Group == "more")) rows = [.. rows.Select(r => (r.Row with { Group = r.Row.State is SessionStates.Active or SessionStates.Locked ? "here" : "away" }, r.Score, r.Admin))];
        var sorted = rows.OrderBy(r => Array.IndexOf(Groups, r.Row.Group)).ThenBy(r => r.Row.Group == "more" ? Array.IndexOf(States, r.Row.State) > 1 : false).ThenBy(r => words.Count > 0 ? r.Score : 0).ThenBy(r => r.Admin)
            .ThenBy(r => Array.IndexOf(States, r.Row.State)).ThenBy(r => r.Row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Row.Hostname, StringComparer.CurrentCultureIgnoreCase).Select(r => r.Row).ToList();
        var places = known.Select(c => (c.CustomerId, c.SiteId, c.Customer, c.Site)).Distinct().ToList();
        var more = !sorted.Exists(r => r.Group == "more") ? null : places.Count > 1 ? "Weitere Geräte der Ansprechpartner" : places[0].SiteId is null ? $"Weitere Geräte beim Kunden {places[0].Customer}" : $"Weitere Geräte am Standort {places[0].Site}";
        return new([.. sorted.Take(MaxRows)], sorted.Count, more, [.. known.Select(c => new ChatTargetContact(c.Name, c.Position, c.Phone, c.Mobile, c.Customer, c.Site))],
            [.. off.OrderBy(o => o.Hostname, StringComparer.CurrentCultureIgnoreCase).Take(MaxOff)], off.Count);
    }

    private static readonly string[] Groups = ["here", "away", "more"], States = [SessionStates.Active, SessionStates.Locked, SessionStates.Disconnected, "online", "empty", "offline"];

    /// <summary>An Servern steht oft nur ein solches Konto. Gemeint ist damit selten jemand.</summary>
    private static bool IsAdmin(string account) => ChatViews.ShortName(account).ToLowerInvariant() is "administrator" or "admin" or "root";

    /// <returns>null = passt nicht, leer = steht sichtbar da, sonst die Erklärung.</returns>
    private static string? Reason(Device d, Person? p, SearchWord w)
    {
        if (d.Shown.Any(s => s is not null && SearchWords.Finds(s, w.Text)) || p is not null && (SearchWords.Finds(p.Name, w.Text) || SearchWords.Finds(p.Account, w.Text))) return "";
        // Einzelne Buchstaben stehen in fast jeder Notiz.
        if (!SearchWords.IsWide(w.Text)) return null;
        if (d.Tags?.FirstOrDefault(t => SearchWords.Finds(t, w.Text)) is { } tag) return $"Tag: {tag}";
        if (w.Places.TryGetValue(d.Id, out var place)) return place;
        if (d.Hidden?.FirstOrDefault(h => h.Text is { Length: > 0 } t && SearchWords.Finds(t, w.Text)) is { Label: not null } hidden) return $"{hidden.Label}: {SearchWords.Snippet(hidden.Text!, w.Text)}";
        if (d.Kind.Length > 0 && SearchWords.Finds(d.Kind, w.Text)) return d.Kind;
        return SearchWords.Finds(d.Notes, w.Text) ? $"Notiz: {SearchWords.Snippet(d.Notes, w.Text)}" : null;
    }

    private static List<Contact> FindContacts(string text, IReadOnlyList<SearchWord> words, IReadOnlyList<Contact> contacts)
    {
        // Eine Telefonnummer: Wer sie eintippt, sucht den Anrufer.
        var number = Number(text);
        if (number.Length >= 4 && text.All(c => char.IsAsciiDigit(c) || " +-/()".Contains(c)))
            return [.. contacts.Where(c => Number(c.Phone).Contains(number, StringComparison.Ordinal) || Number(c.Mobile).Contains(number, StringComparison.Ordinal)).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxContacts)];
        if (!words.Any(w => w.Text.Length > 2)) return [];
        // „empfang“ allein steht bei fast jedem Kunden. Ein Wort muss die Person selbst meinen, die anderen dürfen auch zu Kunde oder Aufgabe gehören.
        static string Self(Contact c, SearchWord w) => w.Text.Contains('@') ? c.Email : $"{c.Name}\n{c.Email.Split('@')[0]}";
        return [.. contacts.Where(c => words.Any(w => w.Text.Length > 2 && SearchWords.Finds(Self(c, w), w.Text)) && words.All(w => SearchWords.Finds($"{Self(c, w)}\n{c.Position}\n{c.Customer}\n{c.Site}", w.Text)))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxContacts)];
    }

    /// <summary>Nur die Ziffern, ohne Vorwahl des Landes und führende Null: „+49 (0)30 123“ und „030 123“ sind dieselbe Nummer.</summary>
    internal static string Number(string text)
    {
        var clean = text.Replace("(0)", "", StringComparison.Ordinal).Trim();
        var digits = string.Concat(clean.Where(char.IsAsciiDigit));
        if (clean.StartsWith('+') || digits.StartsWith("00", StringComparison.Ordinal))
        {
            digits = digits.TrimStart('0');
            return digits.StartsWith("49", StringComparison.Ordinal) ? digits[2..] : digits;
        }
        return digits.TrimStart('0');
    }

    /// <summary>„Greta Platzhalter“ ist auch „greta.platzhalter“ und „Platzhalter, Greta“.</summary>
    private static bool SameName(string contact, Person p)
    {
        static HashSet<string> Parts(string s) => [.. s.ToLowerInvariant().Replace("ä", "ae", StringComparison.Ordinal).Replace("ö", "oe", StringComparison.Ordinal).Replace("ü", "ue", StringComparison.Ordinal).Replace("ß", "ss", StringComparison.Ordinal)
            .Split([' ', '.', ',', '_', '-'], StringSplitOptions.RemoveEmptyEntries)];
        var name = Parts(contact);
        return name.Count > 1 && (name.SetEquals(Parts(p.Name)) || name.SetEquals(Parts(ChatViews.ShortName(p.Account).Split('@')[0])));
    }

    // ---- Laden ----

    /// <param name="lists">Dazu alle Kunden und Standorte für die Auswahl.</param>
    public async Task<ChatTargetList> FindAsync(BastionDbContext db, EffectiveAccess access, AssignmentReview? review, string? search, Guid? customer, Guid? site, bool onlyHere, bool lists, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var text = (search ?? "").Trim();
        if (text.Length > 100) text = text[..100];
        var allowed = UserAccess.FilterDevices(UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView), access, Permissions.ChatWriteSend).Where(a => a.RemovalRequestedUtc == null);
        var agents = allowed;
        if (customer is not null) agents = agents.Where(a => a.Site!.CustomerId == customer);
        if (site is not null) agents = agents.Where(a => a.SiteId == site);
        var words = await SearchWords.LoadAsync(db, text, review, ct);
        // Angaben zum Kunden selbst zählen nur, wenn man ihn sehen darf.
        var seen = access.CustomerIds(Permissions.CustomersView)?.ToHashSet();
        var devices = await LoadAsync(db, agents, id => seen is null || seen.Contains(id), ct);
        var contacts = text.Length == 0 ? [] : await ContactsAsync(db, access, customer, site, ct);
        var found = Match(text, words, devices, contacts, onlyHere);
        if (lists)
        {
            var places = await allowed.Where(a => a.Site != null).Select(a => new { Site = a.SiteId!.Value, a.Site!.Name, a.Site.CustomerId, Customer = a.Site.Customer!.Name }).Distinct().ToListAsync(ct);
            found = found with
            {
                Customers = [.. places.DistinctBy(p => p.CustomerId).OrderBy(p => p.Customer, StringComparer.CurrentCultureIgnoreCase).Select(p => new ChatTargetPlace(p.CustomerId, p.Customer))],
                Sites = [.. places.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => new ChatTargetPlace(p.Site, p.Name, p.CustomerId, p.Customer))],
            };
        }
        // Der Suchtext ist oft ein Name oder eine Telefonnummer und gehört nicht ins Log.
        logger.LogDebug("Neuer Chat: {Words} Suchwörter, {Devices} Geräte geprüft, {Total} Benutzer und {Contacts} Ansprechpartner gefunden, {Off} Geräte ohne Chat, {Milliseconds} ms",
            words.Count, devices.Count, found.Total, found.Contacts.Count, found.OffTotal, watch.ElapsedMilliseconds);
        return found;
    }

    private async Task<List<Device>> LoadAsync(BastionDbContext db, IQueryable<AgentEntity> agents, Func<Guid, bool> customerSeen, CancellationToken ct)
    {
        var rows = await agents.Select(a => new
        {
            // Nur was gebraucht wird: Das Inventar eines Geräts kann mehrere Megabyte groß sein.
            Agent = new AgentEntity
            {
                Id = a.Id, Hostname = a.Hostname, SystemHostname = a.SystemHostname, OsPlatform = a.OsPlatform, Architecture = a.Architecture, AgentVersion = a.AgentVersion, SmallJson = a.SmallJson, HealthJson = a.HealthJson, SessionsJson = a.SessionsJson,
                LastUser = a.LastUser, LastSeenUtc = a.LastSeenUtc, SerialNumber = a.SerialNumber, PublicIp = a.PublicIp, LastRemoteIp = a.LastRemoteIp, Tags = a.Tags, Notes = a.Notes, DeviceType = a.DeviceType, DeviceTypeOverride = a.DeviceTypeOverride, IsLaptop = a.IsLaptop,
            },
            a.SiteId, Site = a.Site!.Name, a.Site.Address, SiteCity = a.Site.City, CustomerId = (Guid?)a.Site.CustomerId, Customer = a.Site.Customer!.Name, a.Site.Customer.Number, a.Site.Customer.Matchcode,
        }).ToListAsync(ct);
        var applies = await rules.ResolveAsync(db, agents, ct);
        var chats = (await db.Chats.AsNoTracking().Where(c => agents.Any(a => a.Id == c.AgentId)).Select(c => new { c.Id, c.AgentId, c.AccountKey, c.Name, c.Done }).ToListAsync(ct)).ToLookup(c => c.AgentId);
        List<(Device Device, AgentEntity Agent, List<(string Account, string State)> People)> list = [];
        foreach (var r in rows)
        {
            var (a, online) = (r.Agent, tracker.IsConnected(r.Agent.Id));
            var view = DeviceSessions.View(a, online);
            // Der Agent nennt das Konto so, wie es auch im Chat heißt. View schreibt es nur für die Anzeige um.
            List<(string, string)> people = view.Users.Count > 0 ? [.. DeviceSessions.Parse(a.SessionsJson)!.Users.Select(u => (u.User, u.State))]
                : string.IsNullOrEmpty(a.LastUser) ? [] : [(a.LastUser, !online ? "offline" : view.Kind == "empty" ? "empty" : "online")];
            var off = !ChatRule.Supports(a) ? ChatViews.Unsupported(a) : applies.GetValueOrDefault(a.Id)?.Rule.AppliesTo(a) != true ? SwitchedOff : people.Count == 0 ? "An diesem Gerät war noch niemand angemeldet." : null;
            List<(string, string?)> hidden = [("Computername", a.SystemHostname), ("Seriennummer", a.SerialNumber), ("IP", a.PublicIp), ("IP", a.LastRemoteIp)];
            if (r.CustomerId is { } id && customerSeen(id)) hidden.AddRange([("Kundennummer", r.Number), ("Kurzname", r.Matchcode), ("Anschrift", r.Address), ("Ort", r.SiteCity)]);
            list.Add((new(a.Id, a.Hostname, r.CustomerId, r.Customer, r.SiteId, r.Site, online, a.LastSeenUtc, [], off, a.Tags, a.Notes, NetworkDeviceKinds.ForAgent(a).Label, hidden, applies.GetValueOrDefault(a.Id)?.Rule.FileMb ?? ChatRule.DefaultFileMb), a, people));
        }
        var names = await NamesAsync(db, [.. list.Where(l => l.Device.Off is null).SelectMany(l => l.People.Select(p => Scope(l.Agent, l.Device.CustomerId, p.Account)))], ct);
        return [.. list.Select(l => l.Device with
        {
            People = [.. l.People.Select(p =>
            {
                var chat = chats[l.Device.Id].FirstOrDefault(c => c.AccountKey == ChatService.KeyOf(p.Account));
                var name = chat is { Name.Length: > 0 } ? chat.Name : names.GetValueOrDefault(Scope(l.Agent, l.Device.CustomerId, p.Account)) is { Length: > 0 } full ? full : Guess(ChatViews.ShortName(p.Account));
                return new Person(p.Account, name, p.State, chat?.Id, chat is { Done: false });
            })],
        })];
    }

    /// <summary>Wo der volle Name eines Kontos steht: am Gerät selbst oder, bei einem Domänenkonto, am Domänencontroller desselben Kunden.</summary>
    private static (Guid Place, string Account) Scope(AgentEntity a, Guid? customer, string account)
    {
        var domain = account.Contains('@') || account.Split('\\') is { Length: > 1 } parts && parts[0] != "." && !string.Equals(parts[0], a.ComputerName, StringComparison.OrdinalIgnoreCase);
        return (domain && customer is { } c ? c : a.Id, ChatViews.ShortName(account).Split('@')[0].ToLowerInvariant());
    }

    /// <summary>Ohne vollen Namen im Inventar: „olga.vorlage“ heißt Olga Vorlage. Alles andere bleibt, wie es ist.</summary>
    internal static string Guess(string account)
        => account.Split('.') is { Length: 2 } parts && parts.All(p => p.Length > 1 && p.All(c => char.IsLetter(c) || c == '-')) ? string.Join(' ', parts.Select(p => string.Join('-', p.Split('-').Select(w => w.Length > 0 ? char.ToUpper(w[0]) + w[1..] : w)))) : account;

    internal sealed class NameRow
    {
        public Guid Place { get; set; }
        public string Account { get; set; } = "";
        public string FullName { get; set; } = "";
    }

    private readonly ConcurrentDictionary<(Guid Place, string Account), (string Name, DateTimeOffset Until)> _names = new();

    /// <summary>Volle Namen aus dem Inventar. Eine Domäne kann Tausende Konten haben, deshalb wird nur geholt, was noch nicht bekannt ist.</summary>
    private async Task<Dictionary<(Guid, string), string>> NamesAsync(BastionDbContext db, HashSet<(Guid Place, string Account)> wanted, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var old in _names.Where(n => n.Value.Until < now).Select(n => n.Key).ToList()) _names.TryRemove(old, out _);
        var missing = wanted.Where(w => !_names.ContainsKey(w)).ToList();
        if (missing.Count > 0)
        {
            var accounts = missing.Select(m => m.Account).Distinct().ToArray();
            var places = missing.Select(m => m.Place).Distinct().ToArray();
            var rows = await db.Database.SqlQuery<NameRow>($"""
                SELECT x.place, x.account, x.full_name FROM (
                    SELECT CASE WHEN a.users_json->>'mode' = 'ad' THEN s.customer_id ELSE a.id END AS place, lower(u->>'name') AS account, u->>'fullName' AS full_name
                    FROM agents a LEFT JOIN sites s ON s.id = a.site_id
                    CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(a.users_json->'users') = 'array' THEN a.users_json->'users' ELSE '[]'::jsonb END) u
                    WHERE a.id = ANY({places}) OR a.users_json->>'mode' = 'ad' AND s.customer_id = ANY({places})
                ) x WHERE x.account = ANY({accounts}) AND coalesce(x.full_name, '') <> ''
                """).ToListAsync(ct);
            var found = rows.GroupBy(r => (r.Place, r.Account)).ToDictionary(g => g.Key, g => g.First().FullName.Trim());
            foreach (var m in missing) _names[m] = (found.GetValueOrDefault(m) ?? "", now + NamesFor);
            logger.LogDebug("Neuer Chat: Namen zu {Missing} Konten im Inventar gesucht, {Found} gefunden", missing.Count, found.Count);
        }
        return wanted.ToDictionary(w => w, w => _names.TryGetValue(w, out var n) ? n.Name : "");
    }

    private static async Task<List<Contact>> ContactsAsync(BastionDbContext db, EffectiveAccess access, Guid? customer, Guid? site, CancellationToken ct)
    {
        if (!access.HasAny(Permissions.CustomersViewContacts)) return [];
        var allowed = access.CustomerIds(Permissions.CustomersViewContacts)?.ToList();
        return await db.CustomerContacts.AsNoTracking().Where(c => (allowed == null || allowed.Contains(c.CustomerId)) && (customer == null || c.CustomerId == customer) && (site == null || c.SiteId == null && db.Sites.Any(s => s.Id == site && s.CustomerId == c.CustomerId) || c.SiteId == site))
            .Select(c => new Contact(c.Name, c.Position, c.Email, c.Phone, c.Mobile, c.CustomerId, db.Customers.Where(x => x.Id == c.CustomerId).Select(x => x.Name).FirstOrDefault(), c.SiteId, db.Sites.Where(x => x.Id == c.SiteId).Select(x => x.Name).FirstOrDefault())).ToListAsync(ct);
    }
}
