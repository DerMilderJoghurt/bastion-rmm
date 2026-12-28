using System.Globalization;
using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.CustomFields;
using Bastion.Server.Data;
using Bastion.Server.Infrastructure;
using Bastion.Server.LocalGroups;
using Bastion.Server.Pages;
using Bastion.Server.Pages.Devices;
using Bastion.Server.Users;
using Bastion.Server.Vulnerabilities;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;
using Fact = Bastion.Server.Infrastructure.InfraSearch.Fact;

namespace Bastion.Server.Search;

/// <summary>
/// „In diesem Gerät suchen“ (ab 0.79.0): alles, was Bastion zu einem Gerät gespeichert hat, also auch, wenn es offline ist. Jedes Wort muss am selben Eintrag stehen.
/// Durchsucht wird nur, was der Benutzer auf der Seite des Geräts selbst sehen darf. Kennwörter, BitLocker-Schlüssel und eigene Felder der Art „Kennwort“ sind nie dabei.
/// </summary>
public static class DeviceSearch
{
    /// <summary>Treffer je Bereich, solange alle durchsucht werden, und wenn nur einer gefragt ist.</summary>
    public const int PerArea = 5, PerSingle = 100;
    public const int MinLength = 2;
    /// <summary>Was der Titel ist, etwa „Seriennummer“ oder „Monitor“. Danach lässt sich suchen, es steht aber schon grau darunter.</summary>
    private const string Kind = "Angabe";

    /// <param name="Href">Reiter, in dem der Eintrag steht.</param>
    /// <param name="Mark">Texte, an denen die Seite die Zeile erkennt, so wie sie dort stehen. null = der Link öffnet den Eintrag selbst.</param>
    public sealed record Hit([property: AsIs] string Title, [property: AsIs] string? Sub, string Href, [property: AsIs] IReadOnlyList<string>? Mark);
    public sealed record Group(string Key, string Title, [property: AsIs] string Icon, int Total, IReadOnlyList<Hit> Hits);

    /// <param name="Text">Steht grau darunter, wenn kein Wort in einer Angabe gefunden wurde.</param>
    /// <param name="Mark">Weitere Texte derselben Zeile, falls der Titel öfter vorkommt.</param>
    internal sealed record Entry(string Title, IReadOnlyList<Fact> Facts, string? Text = null, string? Href = null, IReadOnlyList<string>? Mark = null);
    /// <param name="Said">Die Texte stammen vom Agent und sind auf Deutsch gespeichert, die Seite zeigt sie übersetzt.</param>
    internal sealed record Area(string Key, string Title, string Icon, string Href, IEnumerable<Entry> Entries, bool Said = false, bool Marks = true);

    // ---- Suchen ----
    /// <param name="only">Nur diesen Bereich, dann mehr Treffer.</param>
    internal static List<Group> Find(IEnumerable<Area> areas, string text, string? only)
    {
        var words = SearchWords.Split(CleanText.Of(text) ?? "");
        if (words.Length == 0 || words.All(w => w.Length < MinLength)) return [];
        var (per, foreign) = (only is null ? PerArea : PerSingle, !Texts.Current.Language.IsGerman);
        var found = new List<(int Rank, Group Group)>();
        foreach (var area in areas.Where(a => only is null || a.Key == only))
        {
            string Said(string value) => area.Said && foreign ? Texts.Say(value) : value;
            var hits = new List<(int Rank, Hit Hit)>();
            foreach (var e in area.Entries)
            {
                var title = Said(e.Title);
                var facts = e.Facts.Select(f => new Fact(foreign ? Texts.Say(f.Name) : f.Name, f.Name == Kind && foreign ? Texts.Say(f.Value) : Said(f.Value))).ToList();
                if (!words.All(w => SearchWords.Has(title, w) || facts.Any(f => SearchWords.Has(f.Value, w)))) continue;
                var rank = title.StartsWith(words[0], StringComparison.CurrentCultureIgnoreCase) ? 0 : words.All(w => SearchWords.Has(title, w)) ? 1 : words.Any(w => SearchWords.Has(title, w)) ? 2 : 3;
                var sub = InfraSearch.WhereOf(words, title, facts.Where((f, i) => e.Facts[i].Name != Kind)) ?? (e.Text is { Length: > 0 } t ? foreign ? Texts.Say(t) : t : null);
                hits.Add((rank, new(title, sub, e.Href ?? area.Href, area.Marks ? [title, .. e.Mark?.Select(Said) ?? []] : null)));
            }
            if (hits.Count > 0)
                found.Add((hits.Min(h => h.Rank), new(area.Key, area.Title, area.Icon, hits.Count, [.. hits.OrderBy(h => h.Rank).ThenBy(h => h.Hit.Title, StringComparer.CurrentCultureIgnoreCase).Take(per).Select(h => h.Hit)])));
        }
        // Wo der Name selbst passt, steht vor den Bereichen, in denen das Wort nur in einer Angabe vorkommt.
        return [.. found.OrderBy(f => f.Rank > 1).Select(f => f.Group)];
    }

    // ---- Was es zu durchsuchen gibt ----
    /// <param name="may">Darf der Benutzer das an diesem Gerät, und ist es dort nicht gesperrt?</param>
    internal static async Task<List<Area>> AreasAsync(BastionDbContext db, AgentEntity agent, Func<string, bool> may, bool global, IServiceProvider services, CancellationToken ct)
    {
        var page = $"/devices/{agent.Id}";
        string Tab(string tab) => $"{page}?tab={tab}";
        var hardware = Read<HardwareDto>(agent.HardwareJson);
        var system = may(Permissions.Any.ServicesView);
        string[] kinds = [.. system ? AgentActions.SystemKinds.Where(k => may(AreaRights.For(k)) && (k != AgentActions.SystemEvents || may(Permissions.EventsView))) : [], AgentActions.Updates, AgentActions.Firewall, AgentActions.TerminalSessions, AgentActions.HyperVList, AgentActions.ProxmoxList, AgentActions.DockerList, AgentActions.Autostart];
        var saved = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && kinds.Contains(s.Kind)).ToDictionaryAsync(s => s.Kind, s => s.DataJson, ct);
        T? Saved<T>(string permission, string kind) where T : class => may(permission) ? Read<T>(saved.GetValueOrDefault(kind)) : null;

        var roles = await ServerRoles.ServerRoleBook.ForAsync(db, agent, may, ct);
        List<Area> areas =
        [
            new("overview", "Übersicht", "M3 3h7v9H3zM14 3h7v5h-7zM14 12h7v9h-7zM3 16h7v5H3z", page, Overview(agent, hardware)),
        ];
        if (may(Permissions.DevicesViewHardware)) areas.Add(new("hardware", "Hardware", "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4", Tab("hardware"), HardwareRows(agent, hardware)));
        // Seit der 0.103.0 stehen die Konten der Domäne unter „Active Directory“, sobald der Agent sie meldet.
        var domain = may(Permissions.AdView) ? await services.GetRequiredService<ActiveDirectory.AdDesk>().LoadAsync(agent.Id, ct, AdKinds.Base, AdKinds.Objects, AdKinds.Policies) : null;
        if (system)
            areas.Add(new("areas", "Bereiche im Reiter „System“", "M4 6h16M4 12h16M4 18h10", Tab("system"), SystemMenu.All.Where(m => saved.ContainsKey(m.Kind) && may(AreaRights.For(m.Kind)) && SystemMenu.Shows(m.Kind, roles)).Select(m => new Entry(m.Title, [], m.Text, Tab(SystemMenu.TabOf(m, roles)))), Said: true, Marks: false));
        if (may(Permissions.SoftwareView))
            areas.Add(new("software", "Software", "M12 3l8 4.5v9L12 21l-8-4.5v-9zM4 7.5l8 4.5 8-4.5M12 12v9", Tab("software"), Rows(agent.SoftwareJson).Select(s =>
                new Entry(Of(s, "name"), [new("Hersteller", Of(s, "publisher")), new("Version", Of(s, "version")), new("Benutzer", Of(s, "user")), new("Ordner", Of(s, "location")), new("Kennung", Of(s, "id"))], Join(Of(s, "version"), Of(s, "publisher")), Mark: [Of(s, "version")]))));
        if (may(Permissions.ServicesView))
            areas.Add(new("services", "Dienste", "M4 5h16v6H4zM4 13h16v6H4zM8 8h.01M8 16h.01M12 8h4M12 16h4", Tab("services"), Rows(agent.ServicesJson).Select(s =>
                new Entry(Of(s, "displayName") is { Length: > 0 } shown ? shown : Of(s, "name"), [new("Dienstname", Of(s, "name")), new("Beschreibung", Of(s, "description"))], Join(Of(s, "name"), ServiceState(Of(s, "status"))), Mark: [Of(s, "name")]))));
        if (Saved<UpdateStateDto>(Permissions.UpdatesView, AgentActions.Updates) is { } updates)
            areas.Add(new("updates", "Updates", "M20 12a8 8 0 1 1-2.3-5.7M20 4v5h-5", Tab("updates"), UpdateRows(updates)));
        if (domain?.Tree is { } tree)
        {
            areas.Add(new("directory", "Active Directory", "M10 3h4v4h-4zM4 17h4v4H4zM16 17h4v4h-4zM12 7v5M6 17v-5h12v5", $"{Tab("ad")}&ad=dir", Enumerable.Range(0, tree.Items.Count).Where(i => !tree[i].Is(AdFlags.Hidden) && tree[i].Kind != AdObjectKinds.Domain).Select(i => (i, o: tree[i])).Select(x =>
                new Entry(x.o.Name, [new("Anmeldename", tree.SamOf(x.i)), new("Anzeigename", x.o.Display ?? ""), new("E-Mail-Adresse", x.o.Mail ?? ""), new("Beschreibung", x.o.Text ?? ""), new("Abteilung", x.o.Department ?? "")],
                    Join(Texts.Say(ActiveDirectory.AdViews.Type(x.o)), tree.Path(x.o.Parent)), $"{Tab("ad")}&ad=dir&folder={(AdObjectKinds.Folder(x.o.Kind) ? x.o.Id : $"{tree[x.o.Parent].Id}&item={x.o.Id}")}"))));
            areas.Add(new("policies", "Gruppenrichtlinien", "M6 3h9l4 4v14H6zM9 11h7M9 15h7", $"{Tab("ad")}&ad=pol", (domain.Policies?.Items ?? []).Select(p =>
                new Entry(p.Name, [new("Beschreibung", p.Text ?? "")], string.Join(", ", p.Links.Select(l => l.Name).Distinct()), $"{Tab("ad")}&ad=pol&policy={p.Id}"))));
        }
        else if (may(Permissions.LocalUsersView) && Read<LocalUsersDto>(agent.UsersJson)?.Users is { } users)
            areas.Add(new("users", "Benutzer", "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0", Tab("users"), users.Select(u =>
                new Entry(u.Name, [new("Name", u.FullName ?? ""), new("Beschreibung", u.Description ?? ""), new("Ordner", u.Container ?? "")], Join(u.FullName, u.Admin ? "Administrator" : null, u.Enabled ? null : "Deaktiviert")))));
        if (LocalGroupService.MinVersion(agent.OsPlatform) is not null && may(Permissions.LocalGroupsManageView) && await db.LocalGroupStates.AsNoTracking().FirstOrDefaultAsync(s => s.AgentId == agent.Id, ct) is { } groups)
            areas.Add(new("groups", "Lokale Gruppen", "M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM2 21a7 7 0 0 1 14 0M17 11a4 4 0 0 0 0-8M22 21a7 7 0 0 0-5-6.7", $"{Tab("users")}&view=groups", LocalGroupService.Groups(groups).Select(g =>
                new Entry(LocalGroupService.Title(g), [.. g.Members.Select(m => new Fact("Mitglied", m.Name ?? m.Sid))]))));
        if (roles.Count > 0)
            areas.Add(new("serverroles", ServerRoles.ServerRoleBook.TitleFor(agent), ServerRoles.ServerRoleBook.Icon, Tab(ServerRoles.ServerRoleBook.AnyKey), roles.Select(r => new Entry(r.Role.Title, [], r.Stand?.Text, Tab(r.Role.Key))), Said: true));
        if (Rows(may(Permissions.TerminalView) ? saved.GetValueOrDefault(AgentActions.TerminalSessions) : null).ToList() is { Count: > 0 } sessions)
            areas.Add(new("sessions", "Terminalserver", "M3 4h18v12H3zM8 20h8M12 16v4", Tab("sessions"), sessions.Select(s => new Entry(Of(s, "user"), [new("Verbunden von", Of(s, "client"))], Of(s, "client")))));
        if (may(Permissions.RolesView) && agent.EffectiveDeviceType == "Server" && agent.OsPlatform == "windows")
            areas.Add(new("roles", "Rollen und Features", "M4 6h6v6H4zM14 6h6v6h-6zM4 16h16v4H4z", Tab("roles"), Rows(agent.RolesJson).Select(r => new Entry(Of(r, "displayName") is { Length: > 0 } shown ? shown : Of(r, "name"), [new("Systemname", Of(r, "name"))], Of(r, "name")))));
        if (Saved<FirewallDto>(Permissions.FirewallView, AgentActions.Firewall)?.Rules is { } rules)
            areas.Add(new("firewall", "Firewall", "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6z", Tab("firewall"), rules.Select(r => new Entry(r.Name,
                [new("Port", r.LocalPort ?? ""), new("Port der Gegenstelle", r.RemotePort ?? ""), new("Programm", r.Program ?? ""), new("Gegenstelle", r.Remote ?? ""), new("Protokoll", r.Protocol ?? ""), new("Beschreibung", r.Description ?? "")],
                Join(r.In ? "Eingehend" : "Ausgehend", r.Allow ? "Zulassen" : "Blockieren", r.Protocol, r.LocalPort)))));
        foreach (var (key, title, permission, kind) in new[] { ("hyperv", "Hyper-V", Permissions.HyperVView, AgentActions.HyperVList), ("proxmox", "Proxmox", Permissions.ProxmoxView, AgentActions.ProxmoxList), ("docker", "Docker", Permissions.DockerView, AgentActions.DockerList) })
            if (Rows(may(permission) ? saved.GetValueOrDefault(kind) : null).ToList() is { Count: > 0 } guests)
                areas.Add(new(key, title, "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z", Tab(key), guests.Select(g => new Entry(Of(g, "name"),
                    [new("Image", Of(g, "image")), new("Projekt", Of(g, "project")), new("Ports", Of(g, "ports")), new("Kennung", key == "proxmox" ? Of(g, "vmId") : ""), new("Knoten", Of(g, "node")), new("Tags", Of(g, "tags"))], Join(Of(g, "image"), Of(g, "node"))))));
        if (Saved<AutostartDto>(Permissions.AutostartView, AgentActions.Autostart)?.Items is { } starts)
            areas.Add(new("autostart", "Autostart und Aufgaben", "M12 7v5l3 3M12 21a9 9 0 1 1 0-18 9 9 0 0 1 0 18z", $"{page}/autostart", starts.Select(s =>
                new Entry(s.Name, [new("Befehl", s.Command ?? ""), new("Benutzer", s.User ?? "")], s.Command, s.Task ? $"{page}/tasks" : null))));
        if (may(Permissions.ChecksView)) areas.Add(new("checks", "Checks", "M3 12l4 4L15 8M12 15l1 1 8-8", Tab("checks"), await ChecksAsync(db, agent, services.GetRequiredService<CheckService>(), Tab("checks"), ct), Marks: false));
        if (may(Permissions.DevicesViewFields)) areas.Add(new("custom", "Eigene Felder", "M5 4h14v16H5zM8 8h8M8 12h8M8 16h5", Tab("custom"), await FieldsAsync(agent, services.GetRequiredService<CustomFieldService>(), ct)));
        if (Saved<AntivirusStateDto>(Permissions.ServicesViewAntivirus, AvArea.Area) is { } guard)
            areas.Add(new("antivirus", "Virenscanner", "M8 9a4 4 0 0 1 8 0M7 9h10v5a5 5 0 0 1-10 0zM12 9v10M3 8l4 2M21 8l-4 2M3 13h4M17 13h4", Tab("antivirus"), [
                .. guard.Products.Select(p => new Entry(p.Name, [new("Hersteller", p.Maker ?? ""), new("Version", p.Version ?? "")], Join(p.Maker, p.Version))),
                .. (guard.Threats ?? []).Select(t => new Entry(t.Name, [new("Datei", string.Join(", ", t.Files)), new("Benutzer", t.User ?? "")], t.Files.FirstOrDefault(), $"{Tab("antivirus")}#funde")),
                .. DefenderSettings.All.Where(s => guard.Defender is { Enabled: true } d && d.Values.ContainsKey(s.Key)).Select(s => new Entry(s.Title, [new("Name bei Microsoft", s.Name)], s.Say(guard.Defender!.Values[s.Key]), $"{Tab("antivirus")}#einstellungen"))]));
        if (may(Permissions.VulnerabilitiesView))
            areas.Add(new("vulnerabilities", "Schwachstellen", "M12 3l8 3v6c0 5-3.4 8-8 9-4.6-1-8-4-8-9V6zM12 8v4M12 15.5h.01", Tab("vulnerabilities"), await VulnerabilitiesAsync(db, agent.Id, ct)));
        if (global && await services.GetRequiredService<AssignmentReview>().ForDeviceAsync(agent.Id, ct) is { } review)
            areas.Add(new("assignments", "Zuweisungen", "M4 7h10M4 12h16M4 17h7M17 5v4M10 15v4", Tab("assignments"), review.List.Where(r => r.Applies).Select(r => new Entry(r.Name, [], r.Type))));
        areas.Add(new("links", "Verknüpfungen", "M10 14a4 4 0 0 0 6 0l3-3a4 4 0 0 0-6-6l-1 1M14 10a4 4 0 0 0-6 0l-3 3a4 4 0 0 0 6 6l1-1", Tab("links"),
            (await db.DeviceLinks.AsNoTracking().Where(l => l.AgentId == agent.Id).ToListAsync(ct)).Select(l => new Entry(l.Title, [new("Adresse", l.Url), new("Beschreibung", l.Description ?? "")], l.Url))));
        var offered = roles.Where(r => r.Role.Service is not null).Select(r => (r.Role, Service: ServerServices.Find(r.Role.Service)!)).ToList();
        string[] serviceKinds = [.. offered.Select(s => s.Service.Kind)];
        var states = await db.AgentSnapshots.AsNoTracking().Where(s => s.AgentId == agent.Id && serviceKinds.Contains(s.Kind)).ToDictionaryAsync(s => s.Kind, s => s.DataJson, ct);
        foreach (var (role, service) in offered)
            if (ServerRoles.Services.ServiceStore.Read(states.GetValueOrDefault(service.Kind)) is { } state)
                areas.Add(new("srv-" + service.Key, service.Title, role.Icon, Tab(role.Key), service.Tables.SelectMany(t => ServiceRows(t, state, Tab(role.Key))), Said: true));
        foreach (var item in SystemMenu.All.Where(i => SystemMenu.ServiceOf(i.Kind, roles) is null))
            if (saved.TryGetValue(item.Kind, out var json))
                areas.Add(new("sys-" + item.Key, item.Title, item.Icon, Tab(SystemMenu.TabOf(item, roles)), item.Columns is { } columns ? Described(item.Kind, columns, json) : OwnRows(item.Kind, json), Said: true));
        return areas;
    }

    private static T? Read<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); } catch (JsonException) { return null; }
    }

    private static List<JsonElement> Rows(string? json) => Read<List<JsonElement>>(json)?.Where(r => r.ValueKind == JsonValueKind.Object).ToList() ?? [];

    private static string Of(JsonElement row, string key) => !row.TryGetProperty(key, out var v) ? "" : v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.Array => string.Join(", ", v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())), _ => "",
    };

    private static string Join(params string?[] texts) => string.Join(" · ", texts.Where(t => !string.IsNullOrWhiteSpace(t)));
    private static string ServiceState(string status) => status switch { "running" => "Läuft", "stopped" => "Gestoppt", "failed" => "Fehler", "paused" => "Angehalten", _ => "" };

    /// <summary>Eine Angabe wie „Seriennummer“: Gesucht wird nach dem Wert oder dem Namen, markiert wird der Wert.</summary>
    private static Entry One(string name, string? value, string? href = null) => new(value ?? "", [new(Kind, name)], name, href);

    private static List<Entry> Overview(AgentEntity a, HardwareDto? hardware)
    {
        var ov = DeviceOverview.From(a, hardware, Read<List<NetworkAdapterDto>>(a.NetworkJson) ?? []);
        List<Entry> rows =
        [
            One("Computername", a.ComputerName), One("Gerätetyp", ov.Type), One("Betriebssystem", a.OsDescription), One("Version", a.OsDisplayVersion), One("Build", a.OsBuild ?? a.OsVersion), One("Zeitzone", ZoneNames.Of(a.TimeZone)), One("Domäne", ov.Domain),
            One("AD-Organisationseinheit", a.AdOu), One("DNS-Hostname", ov.DnsName), One("Letzter Benutzer", DeviceSessions.Last(a)), One("Öffentliche IP", ov.PublicIp), One("Agent-Version", a.AgentVersion), .. a.Tags.Select(t => One("Tag", t)),
        ];
        rows.AddRange(a.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => One("Notizen", line)));
        return [.. rows.Where(r => r.Title.Length > 0)];
    }

    private static List<Entry> HardwareRows(AgentEntity a, HardwareDto? hw)
    {
        var fw = hw?.Firmware;
        List<Entry> rows =
        [
            One("Hersteller", a.Manufacturer), One("Modell", a.Model), One("Seriennummer", a.SerialNumber), One("CPU", fw?.Cpu ?? a.CpuModel), One("Arbeitsspeicher", IndexModel.FormatBytes(a.TotalMemoryBytes)), One("Architektur", fw?.Architecture ?? a.Architecture),
            One("BIOS-Hersteller", fw?.BiosVendor), One("BIOS-Version", fw?.BiosVersion), One("Mainboard-Hersteller", fw?.BoardVendor), One("Mainboard-Modell", fw?.BoardModel), One("Mainboard-Seriennummer", fw?.BoardSerial),
            .. (hw?.Gpus ?? []).Select(g => new Entry(DeviceOverview.GpuName(g.Name), [new(Kind, "Grafikkarte"), new("Treiber", g.Driver ?? "")], "Grafikkarte")),
            .. (hw?.Adapters ?? []).Select(n => new Entry(n.Name, [new(Kind, "Netzwerkadapter"), new("Beschreibung", n.Description ?? ""), new("MAC-Adresse", n.Mac ?? ""), new("IP-Adresse", string.Join(", ", n.Addresses)), new("Gateway", string.Join(", ", n.Gateways)), new("DNS-Server", string.Join(", ", n.Dns))], Join("Netzwerkadapter", n.Addresses.LastOrDefault()), Mark: n.Mac is null ? null : [n.Mac])),
            .. (hw?.Memory ?? []).Select(m => new Entry(m.Slot, [new(Kind, "Arbeitsspeicher"), new("Typ", m.Type ?? ""), new("Hersteller", m.Manufacturer ?? ""), new("Teilenummer", m.PartNumber ?? "")], Join("Arbeitsspeicher", IndexModel.FormatBytes(m.CapacityBytes), m.Type))),
            .. (hw?.Monitors ?? []).Select(m => new Entry(m.Name, [new(Kind, "Monitor"), new("Hersteller", m.Manufacturer ?? ""), new("Anschluss", m.Connection ?? ""), new("Seriennummer", m.Serial ?? "")], "Monitor")),
            .. (Read<List<DriveDto>>(a.DrivesJson) ?? []).Select(d => new Entry(d.Name.Length > 0 ? d.Name : DetailsModel.DriveTitle(d), [new(Kind, "Laufwerk"), new("Bezeichnung", DetailsModel.DriveTitle(d)), new("Dateisystem", d.Format ?? "")], Join("Laufwerk", DetailsModel.DriveTitle(d), IndexModel.FormatBytes(d.TotalBytes)))),
        ];
        return [.. rows.Where(r => r.Title.Length > 0)];
    }

    private static IEnumerable<Entry> UpdateRows(UpdateStateDto s)
        => (s.Available ?? []).Select(u => new Entry(u.Title, [new("KB-Nummer", u.Kb ?? ""), new("Art", u.Category ?? "")], Join("Verfügbar", u.Kb)))
            .Concat((s.Optional ?? []).Select(u => new Entry(u.Title, [new("KB-Nummer", u.Kb ?? ""), new("Art", u.Category ?? "")], Join("Optional", u.Kb))))
            .Concat((s.Apps ?? []).Where(a => a.Available is not null).Select(a => new Entry(a.Name, [new("Kennung", a.Id), new("Neue Version", a.Available!)], $"Verfügbar · {a.Version} → {a.Available}")))
            .Concat((s.Extras ?? []).Select(x => new Entry(x.Name, [new("Hinweis", x.Note ?? ""), new("Neue Version", x.Available ?? "")], Join(x.Source == "macos" ? "Verfügbar" : "Weitere Quellen", x.Available))))
            .Concat((s.Failures ?? []).Select(f => new Entry(f.Title, [new("KB-Nummer", f.Kb ?? ""), new("Grund", f.Reason ?? "")], Join("Fehlgeschlagen", f.Version))))
            .Concat((s.History ?? []).Select(u => new Entry(u.Title, [new("KB-Nummer", u.Kb ?? "")], Join("Verlauf", u.Date?.ToLocalTime().ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)))));

    private static async Task<List<Entry>> ChecksAsync(BastionDbContext db, AgentEntity agent, CheckService checks, string tab, CancellationToken ct)
    {
        var states = await CheckService.StatesAsync(db, agent.Id, ct);
        return [.. (await checks.ForAsync(db, agent.Id, ct)).Where(c => !c.Removed).Select(c =>
        {
            var sensor = checks.Sensors.Find(c.Check.Sensor);
            var (address, message) = (CheckViews.Subject(sensor, c.Check), states.GetValueOrDefault(c.Check.Id)?.Message);
            return new Entry(c.Check.Name, [new("Sensor", sensor?.Name ?? c.Check.Sensor), new("Adresse", address ?? ""), new("Paket", c.Package?.Name ?? ""), new("Meldung", message ?? "")], Join(sensor?.Name, message), $"{tab}&check={c.Check.Id}");
        })];
    }

    private static async Task<List<Entry>> FieldsAsync(AgentEntity agent, CustomFieldService fields, CancellationToken ct)
    {
        var panel = await fields.PanelAsync("device", agent.Id, CustomFieldRules.KindOf(agent), false, ct);
        return [.. panel.Rows.Where(r => r.Field.Type != "password").Select(r => (r.Field, Value: r.Own?.Value is { Length: > 0 } own ? own : r.Inherited?.Value)).Where(r => !string.IsNullOrEmpty(r.Value))
            .Select(r => (r.Field, Shown: CustomFieldRules.Display(r.Field, r.Value!, panel.Users))).Select(r => new Entry(r.Field.Name, [new("Wert", r.Shown)], r.Shown))];
    }

    private static async Task<List<Entry>> VulnerabilitiesAsync(BastionDbContext db, Guid agent, CancellationToken ct)
    {
        var (programs, hits) = await VulnView.DeviceAsync(db, agent, unfixed: false, ct);
        var byProgram = hits.ToLookup(h => h.Program);
        return [.. programs.Select(p => new Entry(p.Name, [new("CVE", string.Join(", ", byProgram[p.Id].Select(h => CveId.Text(h.Cve)))), new("Hersteller", p.Publisher ?? ""), new("Ordner", p.Path ?? "")],
            Join(p.Version, byProgram[p.Id].Select(h => h.Cve).Distinct().Count() is var n && n == 1 ? "1 Schwachstelle" : $"{n} Schwachstellen")))];
    }

    // ---- Reiter „System“ ----
    /// <summary>Zeilen eines Dienstes unter „Serverrollen“. Zahlen und Zeiten sucht niemand.</summary>
    private static IEnumerable<Entry> ServiceRows(ServiceTable table, ServiceStateDto state, string tab)
    {
        var shown = table.Columns.Where(c => c.Type is not ("hidden" or "date" or "day" or "bytes" or "num" or "percent" or "progress")).ToList();
        foreach (var row in state.Tables.GetValueOrDefault(table.Key) ?? [])
        {
            string Text(string key) => row.GetValueOrDefault(key)?.ToString() ?? "";
            var title = Text(table.Columns[0].Key);
            if (string.IsNullOrWhiteSpace(title)) continue;
            if (title.All(char.IsAsciiDigit)) title = $"{table.Title}: {title}";
            var more = shown.Where(c => c.Key != table.Columns[0].Key && !c.Detail && c.Type != "lines").Select(c => Text(c.Key)).Where(v => v.Length > 0).Take(2).ToList();
            yield return new(title, [.. shown.Select(c => new Fact(c.Title, Text(c.Key))).Where(f => f.Value.Length > 0)], string.Join(" · ", [table.Title, .. more]), $"{tab}#{table.Key}", more);
        }
    }

    private static IEnumerable<Entry> Described(string kind, IReadOnlyList<AreaColumn> columns, string json)
    {
        var shown = columns.Where(c => c.Type != "hidden").ToList();
        foreach (var raw in AreaRows.Read(json))
        {
            var row = AreaRows.Short(kind, raw);
            var facts = shown.Where(c => row.GetValueOrDefault(c.Key) is string).Select(c => new Fact(c.Title, (string)row[c.Key])).ToList();
            var title = row.GetValueOrDefault("title") as string ?? facts.FirstOrDefault()?.Value;
            if (string.IsNullOrWhiteSpace(title)) continue;
            // Die ersten Spalten unterscheiden gleichnamige Einträge, etwa dieselbe Erweiterung in zwei Browsern.
            var more = shown.Where(c => c is { Key: not "title", Detail: false, Type: not "lines" } && row.GetValueOrDefault(c.Key) is string).Select(c => (string)row[c.Key]).Take(2).ToList();
            yield return new(title, facts, string.Join(" · ", more), Mark: more);
        }
    }

    /// <summary>Die Bereiche mit eigener Form in js/system.js: Titel, weitere Angaben und was die Zeile sonst noch kennzeichnet.</summary>
    private static IEnumerable<Entry> OwnRows(string kind, string json)
    {
        if (kind == AgentActions.SystemNetwork) return NetworkRows(json);
        return Rows(json).Select(r => kind switch
        {
            AgentActions.SystemPorts => Make(r, "port", ["process", "protocol"], ("process", "Programm"), ("protocol", "Protokoll"), ("address", "Adresse")),
            AgentActions.SystemShares => Make(r, "name", ["path"], ("path", "Ordner"), ("description", "Beschreibung"), ("type", "Art")),
            AgentActions.SystemPrinters => Make(r, "name", ["driver"], ("driver", "Treiber"), ("address", "Adresse"), ("port", "Anschluss"), ("shareName", "Freigegeben als"), ("location", "Standort"), ("comment", "Kommentar"), ("status", "Status")),
            AgentActions.SystemDrivers => Make(r, "name", ["version"], ("provider", "Hersteller"), ("version", "Version"), ("class", "Art"), ("date", "Datum")),
            AgentActions.SystemCertificates => Make(r, "subject", ["thumbprint"], ("issuer", "Aussteller"), ("names", "Weitere Namen"), ("store", "Speicherort"), ("thumbprint", "Fingerabdruck")),
            AgentActions.SystemEvents => Make(r, "source", ["message"], ("message", "Meldung"), ("id", "ID"), ("log", "Protokoll")),
            _ => Make(r, "name", [], ("value", "Stand")),
        }).Where(e => e.Title.Length > 0);

        static Entry Make(JsonElement r, string title, string[] mark, params (string Key, string Name)[] facts)
            => new(Of(r, title), [.. facts.Select(f => new Fact(f.Name, Of(r, f.Key)))], Join([.. facts.Take(2).Select(f => Of(r, f.Key))]), Mark: [.. mark.Select(k => Of(r, k)).Where(t => t.Length > 0)]);
    }

    private static IEnumerable<Entry> NetworkRows(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement is not { ValueKind: JsonValueKind.Object } n) yield break;
        foreach (var (key, name) in new[] { ("dns", "DNS-Server"), ("suffixes", "DNS-Suffixe"), ("proxy", "Proxy") })
            if (Of(n, key) is { Length: > 0 } value) yield return One(name, value);
        foreach (var r in List(n, "routes")) yield return new(Of(r, "target"), [new("Gateway", Of(r, "gateway")), new("Netzwerkkarte", Of(r, "interface")), new(Kind, "Route")], Join("Route", Of(r, "gateway"), Of(r, "interface")), Mark: Of(r, "gateway") is { Length: > 0 } g ? [g] : null);
        foreach (var h in List(n, "hosts")) yield return new(Of(h, "names"), [new("Adresse", Of(h, "address")), new(Kind, "hosts-Datei")], Join("hosts-Datei", Of(h, "address")));

        static IEnumerable<JsonElement> List(JsonElement from, string key) => from.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];
    }
}
