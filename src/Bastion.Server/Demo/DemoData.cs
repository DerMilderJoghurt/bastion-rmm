using System.Text.Json;
using Bastion.Shared.Contracts;
using Bastion.Server.AdminPasswords;
using Bastion.Server.Agents;
using Bastion.Server.Assignments;
using Bastion.Server.Customers;
using Bastion.Server.Patching;
using Bastion.Server.Data;
using Bastion.Server.LocalGroups;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Demo;

/// <summary>
/// Kunden, Standorte und alles, was in Bastion jemand von Hand anlegt. Alle Namen, Firmen und Adressen sind erfunden, Adressen im Internet stammen aus den
/// Bereichen für Beispiele (RFC 5737). Was die Geräte melden, kommt aus <see cref="DemoInventory"/>, was gestern war, aus <see cref="DemoHistory"/>.
/// Neue Funktionen liefern ihre Beispiele hier mit, der Test DemoTests meldet leere Bereiche.
/// </summary>
internal static class DemoData
{
    internal sealed record Place(string Customer, string Site, string City, double Lat, double Lon, string PublicIp, bool Main, string[] Tags);

    // Ein Kunde je Branche, die Standorte liegen in echten Städten, damit die Karte etwas zeigt.
    internal static readonly Place[] Places =
    [
        new("Muster Metallbau GmbH", "Werk Hannover", "Hannover", 52.3759, 9.7320, "203.0.113.21", true, ["Produktion"]),
        new("Muster Metallbau GmbH", "Lager Braunschweig", "Braunschweig", 52.2689, 10.5268, "203.0.113.22", false, []),
        new("Kanzlei Beispiel & Partner", "Kanzlei Hamburg", "Hamburg", 53.5511, 9.9937, "203.0.113.35", true, []),
        new("Hotel Zum Testfall", "Hotel Lübeck", "Lübeck", 53.8655, 10.6866, "198.51.100.14", true, []),
        new("Praxis Dr. Musterfrau", "Praxis Bremen", "Bremen", 53.0793, 8.8017, "198.51.100.40", true, []),
        new("Demo Logistik AG", "Zentrale Dortmund", "Dortmund", 51.5136, 7.4653, "203.0.113.80", true, ["Rechenzentrum"]),
        new("Demo Logistik AG", "Depot Kassel", "Kassel", 51.3127, 9.4797, "203.0.113.81", false, []),
        new("Demo Logistik AG", "Depot München", "München", 48.1351, 11.5820, "203.0.113.82", false, []),
        new("Bäckerei Probe", "Backstube Kiel", "Kiel", 54.3233, 10.1228, "198.51.100.61", true, []),
        new("Architekturbüro Platzhalter", "Büro Berlin", "Berlin", 52.5200, 13.4050, "198.51.100.77", true, []),
    ];

    /// <summary>Anschrift der Standorte, die nicht am Sitz des Kunden liegen.</summary>
    private static readonly Dictionary<string, (string Street, string Extra, string Zip)> Streets = new()
    {
        ["Lager Braunschweig"] = ("Lagerweg 7", "Halle 2", "38100"),
        ["Depot Kassel"] = ("Am Musterbahnhof 21", "Tor 4", "34117"),
        ["Depot München"] = ("Probestraße 88", "", "80331"),
    };

    private static readonly (string Name, string Number, string Code, string Domain, string Street, string Zip, string City, string Phone, string Color, string Notes, string[] Tags, string[] Down)[] Companies =
    [
        ("Muster Metallbau GmbH", "10010", "MUSTER", "metallbau.example", "Musterstraße 1", "30159", "Hannover", "+49 511 5550-100", "#b45309", "Wartungsfenster nur sonntags, in der Woche läuft die Fertigung in drei Schichten.", ["Wartungsvertrag"], ["Wartungsvertrag"]),
        ("Kanzlei Beispiel & Partner", "10020", "KANZLEI", "kanzlei.example", "Beispielallee 12", "20095", "Hamburg", "+49 40 5550-200", "#1e3a8a", "Fernwartung nur nach Rückfrage am Gerät.", ["Wartungsvertrag", "Sensibel"], ["Sensibel"]),
        ("Hotel Zum Testfall", "10030", "HOTEL", "hotel.example", "Am Testhafen 3", "23552", "Lübeck", "+49 451 5550-300", "#0f766e", "Empfang ist rund um die Uhr besetzt.", [], []),
        ("Praxis Dr. Musterfrau", "10040", "PRAXIS", "praxis.example", "Probeweg 8", "28195", "Bremen", "+49 421 5550-400", "#be185d", "Keine Neustarts während der Sprechzeiten.", ["Sensibel"], ["Sensibel"]),
        ("Demo Logistik AG", "10050", "DEMOLOG", "logistik.example", "Demoring 50", "44137", "Dortmund", "+49 231 5550-500", "#4338ca", "", ["Wartungsvertrag", "24/7"], ["24/7"]),
        ("Bäckerei Probe", "10060", "PROBE", "baeckerei.example", "Ofenstraße 4", "24103", "Kiel", "+49 431 5550-600", "#a16207", "Ansprechbar bis 11 Uhr.", [], []),
        ("Architekturbüro Platzhalter", "10070", "PLATZ", "architekten.example", "Entwurfsplatz 9", "10115", "Berlin", "+49 30 5550-700", "#374151", "", ["Neu"], []),
    ];

    /// <summary>Alles, was die übrigen Teile von hier brauchen.</summary>
    internal sealed record World(DateTimeOffset Now, UserEntity Admin, IReadOnlyList<UserEntity> Staff, IReadOnlyList<CustomerEntity> Customers, IReadOnlyList<SiteEntity> Sites, IReadOnlyList<DemoMachine> Machines)
    {
        public SiteEntity SiteOf(DemoMachine m) => Sites[m.Site];
        public CustomerEntity CustomerOf(DemoMachine m) => Customers.First(c => c.Id == SiteOf(m).CustomerId);
        public DemoMachine Machine(string name) => Machines.First(m => m.Name == name);
    }

    /// <summary>Immer dieselbe Kennung je Name, damit Verweise auf ein Gerät das Zurücksetzen überleben.</summary>
    internal static Guid Id(string name) => new(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("demo:" + name)).AsSpan(0, 16));
    internal static string DomainOf(int site) => Companies.First(c => c.Name == Places[site].Customer).Domain;

    public static async Task<World> CreateAsync(IServiceProvider services, BastionDbContext db)
    {
        var time = services.GetRequiredService<TimeProvider>();
        var now = time.GetUtcNow();
        var users = services.GetRequiredService<UserService>();
        var admin = await UserBootstrap.CreateFirstAdminAsync(db, users, time, DemoMode.UserName, DemoMode.Password, "Demo-Admin");
        (admin.CreatedUtc, admin.PasswordChangedUtc, admin.LastLoginUtc) = (now.AddDays(-400), now.AddDays(-30), now.AddHours(-3));
        // Den zweiten Faktor zeigt die Demo mit einem festen Code, der schon ausgefüllt ist (DemoMode.Code). Das Geheimnis hier braucht niemand.
        (admin.TotpEnabled, admin.TotpSecretProtected) = (true, users.ProtectTotp(Totp.NewSecret()));
        admin.DeviceViewsJson = Recent.DeviceViews.Serialize([.. Views.Select(v => Recent.DeviceViews.Clean(v.Name, JsonSerializer.SerializeToElement(new { quick = v.Quick }), "")! with { Color = v.Color })]);
        var staff = await StaffAsync(db, users, time, now);
        var (customers, sites) = Customers(db, services.GetRequiredService<SiteTokens>(), now);
        var machines = DemoMachine.All();
        foreach (var m in machines) db.Agents.Add(Agent(m, sites[m.Site].Id, now));
        var world = new World(now, admin, staff, customers, sites, machines);
        await db.SaveChangesAsync();

        Fields(db, world);
        Assignments(db, world);
        DemoCommands.Create(db, world);
        Links(db, world);
        await DemoAntivirus.SeedAsync(db);
        db.ChangeTracker.Clear();
        return world;
    }

    /// <summary>Zweiter Teil, sobald der Server seine Einstellungen geladen hat: Die Geräte melden ihr Inventar auf dem normalen Weg, danach entsteht der Verlauf.</summary>
    public static async Task FillAsync(IServiceProvider services, BastionDbContext db, World w)
    {
        foreach (var m in w.Machines)
        {
            await using var scope = services.CreateAsyncScope();
            using var hub = ActivatorUtilities.CreateInstance<AgentHub>(scope.ServiceProvider);
            (hub.Context, hub.Clients) = (new DemoHub.Connection(m.Id), new DemoHub.Silence());
            await hub.ReportInventory(DemoInventory.Build(m, w.Now));
        }
        await DemoVulnerabilities.CreateAsync(services, db, w);
        await DemoNetworkDevices.CreateAsync(services, db, w);
        await DemoHistory.CreateAsync(services, db, w);
        await DemoScripts.CreateAsync(services, db, w);
        await DemoCommunity.CreateAsync(db, w);
        await DemoChecks.CreateAsync(services, db, w);
        await DemoM365.CreateAsync(services, db, w);
        await DemoScripts.UseAsync(services, db, w);
        await DemoErrors.CreateAsync(db, w);
        await DemoJobs.CreateAsync(services, db, w);
        await DemoWorkflows.CreateAsync(db, w);
        await DemoBaselines.CreateAsync(db, w);
        DemoCredentials.Create(services, db, w);
        await DemoNotify.CreateAsync(services, db, w);
        await DemoArchive.CreateAsync(db, w);
        Guid nas = (await db.NetworkDevices.OrderBy(d => d.Name).FirstAsync(d => d.Kind == "nas")).Id;
        foreach (var (kind, id) in new[] { ("customer", w.CustomerOf(w.Machine("HL-SRV-01")).Id), ("customer", w.CustomerOf(w.Machine("HAN-SRV-01")).Id), ("device", w.Machine("HL-SRV-01").Id), ("device", w.Machine("DO-DC-01").Id), ("device", w.Machine("HL-KASSE-01").Id),
            ("network", nas), ("assignment", Id("rule:Alle Windows-Server")), ("package", Id("checks:server")) })
            db.Favorites.Add(new FavoriteEntity { UserId = w.Admin.Id, Kind = kind, TargetId = id, CreatedUtc = w.Now.AddDays(-3) });
        await db.SaveChangesAsync();
        // Der Agent aus dem Image gilt hier als freigegeben, alle Geräte haben ihn schon.
        await db.AgentReleases.ExecuteUpdateAsync(s => s.SetProperty(r => r.ReleasedUtc, w.Now.AddDays(-1)).SetProperty(r => r.ReleasedBy, DemoMode.UserName));
        await services.GetRequiredService<Updates.AgentReleases>().ReloadAsync(db);
        // PowerShell 7 und ffmpeg auf den Windows-Geräten, wie es die Agents melden (ab 0.80.0).
        var tools = services.GetRequiredService<Updates.ToolReleases>();
        await tools.ReloadAsync(db);
        foreach (var (m, i) in w.Machines.Where(m => m.Windows).Select((m, i) => (m, i)))
            foreach (var (tool, older, current) in new[] { (ToolSources.PowerShell, "7.6.9", "7.6.11"), (ToolSources.Ffmpeg, "8.1.2-964", "8.1.3-1018") })
            {
                var own = tool == ToolSources.PowerShell && i % 11 == 4;
                db.DeviceTools.Add(new()
                {
                    AgentId = m.Id, Tool = tool, Own = own ? "7.6.10" : null, AtUtc = w.Now.AddHours(-i % 20),
                    Version = own ? null : !m.Online || i % 9 == 7 ? older : tools.All.FirstOrDefault(r => r.Tool == tool)?.Version ?? current,
                    LoadedFrom = own ? null : i % 6 == 5 ? ToolStateDto.Server : ToolStateDto.Internet,
                });
            }
        await db.SaveChangesAsync();
    }

    /// <summary>Filtervorlagen der Geräteliste. Die Schnellfilter heißen wie in devices.js.</summary>
    private static readonly (string Name, string Color, string[] Quick)[] Views =
    [
        ("Server offline", "#ef4444", ["server", "offline"]),
        ("Arbeitsplätze online", "#22c55e", ["workstation", "online"]),
        ("Updates offen", "#f59e0b", ["updates"]),
    ];

    private static AgentEntity Agent(DemoMachine m, Guid site, DateTimeOffset now) => new()
    {
        Id = m.Id, SiteId = site, Hostname = m.Name, OsPlatform = m.Platform, AgentVersion = DemoInventory.AgentVersion,
        // Mit diesem Geheimnis meldet sich nie jemand an, und die Wege dafür sind in der Demo ohnehin zu.
        SecretHash = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32),
        CreatedUtc = now.AddDays(-385 + m.Index * 7), LastRemoteIp = Places[m.Site].PublicIp, Tags = [.. m.Tags], Notes = m.Notes ?? "",
        LastSeenUtc = now, GuardJson = Guard(m, now).ToJson(),
    };

    /// <summary>Jeder Wächter passt auf, bei einigen Geräten hat er schon eingegriffen.</summary>
    private static AgentGuardState Guard(DemoMachine m, DateTimeOffset now) => new(
        new(m.Windows ? GuardKind.Service : m.HomeAssistant ? GuardKind.System : GuardKind.Schedule, true),
        (m.HomeAssistant ? 0 : m.Index % 6) switch
        {
            1 => [new("demo-1", now.AddDays(-4), GuardReason.Stopped, now.AddDays(-4).AddMinutes(-4))],
            2 => [new("demo-1", now.AddDays(-12), GuardReason.Stopped, now.AddDays(-12).AddMinutes(-3))],
            4 => [new("demo-1", now.AddDays(-2), GuardReason.Hung, now.AddDays(-2).AddMinutes(-31)), new("demo-2", now.AddDays(-19), GuardReason.Crashed, now.AddDays(-19).AddMinutes(-2)), new("demo-3", now.AddDays(-47), GuardReason.Boot, now.AddDays(-47).AddMinutes(-5))],
            _ => [],
        });

    private static async Task<List<UserEntity>> StaffAsync(BastionDbContext db, UserService users, TimeProvider time, DateTimeOffset now)
    {
        var roles = db.Roles.Local.ToDictionary(r => r.Name);
        var list = new List<UserEntity>();
        foreach (var (name, display, role, days) in new[] { ("t.muster", "Tina Muster", "Techniker", 0.2), ("j.beispiel", "Jonas Beispiel", "Techniker", 1.1), ("k.probe", "Kira Probe", "Techniker", 0.4), ("azubi", "Alex Azubi", "Nur lesen", 6) })
        {
            var user = UserBootstrap.NewUser(name, display, time);
            // Nur Beispiele für die Liste: Das Kennwort kennt niemand.
            users.SetPassword(user, Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)));
            (user.RoleId, user.Email, user.CreatedUtc, user.PasswordChangedUtc, user.LastLoginUtc) = (roles[role].Id, name + "@systemhaus.example", now.AddDays(-350), now.AddDays(-80), now.AddDays(-days));
            db.Users.Add(user);
            list.Add(user);
        }
        await db.SaveChangesAsync();
        return list;
    }

    private static (List<CustomerEntity>, List<SiteEntity>) Customers(BastionDbContext db, SiteTokens tokens, DateTimeOffset now)
    {
        var customers = new List<CustomerEntity>();
        foreach (var (c, i) in Companies.Select((c, i) => (c, i)))
        {
            var customer = new CustomerEntity
            {
                Id = Id(c.Name), Name = c.Name, Number = c.Number, Matchcode = c.Code, Email = "info@" + c.Domain, Phone = c.Phone, Website = "https://www." + c.Domain, Street = c.Street, Zip = c.Zip, City = c.City, Country = "Deutschland",
                Notes = c.Notes, Tags = c.Tags, InheritedTags = c.Down, CreatedUtc = now.AddDays(-390 + i * 20),
                CompanyJson = new CompanyData { LegalName = c.Name, ImprintStreet = c.Street, ImprintZip = c.Zip, ImprintCity = c.City, ImprintCountry = "Deutschland", ImprintEmail = "info@" + c.Domain, ImprintPhone = c.Phone, BrandColor = c.Color }.ToJson(),
            };
            // Der jüngste Kunde wird gerade erst eingerichtet.
            if (c.Tags.Contains("Neu")) (customer.InSetup, customer.SetupUtc, customer.SetupBy) = (true, now.AddDays(-3), DemoMode.UserName);
            db.Customers.Add(customer);
            customers.Add(customer);
            var (first, last) = DemoMachine.Person(i * 5 + 2);
            db.CustomerContacts.Add(new() { Id = Guid.CreateVersion7(), CustomerId = customer.Id, Name = $"{first} {last}", Position = "Geschäftsführung", Email = $"{DemoMachine.Account(first, last)}@{c.Domain}", Phone = c.Phone, Mobile = "", IsPrimary = true, CreatedUtc = now.AddDays(-300) });
            (first, last) = DemoMachine.Person(i * 5 + 4);
            db.CustomerContacts.Add(new() { Id = Guid.CreateVersion7(), CustomerId = customer.Id, Name = $"{first} {last}", Position = "Verwaltung und EDV", Email = $"{DemoMachine.Account(first, last)}@{c.Domain}", Phone = c.Phone[..^1] + "1", Notes = "Erste Anlaufstelle bei Störungen", CreatedUtc = now.AddDays(-300) });
            db.CustomerLinks.Add(new() { Id = Guid.CreateVersion7(), CustomerId = customer.Id, Title = "Dokumentation", Url = $"https://wiki.systemhaus.example/{c.Code.ToLowerInvariant()}", Description = "Netzplan und Zugänge", CreatedUtc = now.AddDays(-200) });
        }
        var sites = new List<SiteEntity>();
        foreach (var (p, i) in Places.Select((p, i) => (p, i)))
        {
            var company = Companies.First(c => c.Name == p.Customer);
            var (street, extra, zip) = Streets.GetValueOrDefault(p.Site, (company.Street, "", company.Zip));
            var phone = p.Main ? company.Phone : $"{company.Phone[..^1]}{i + 1}";
            var site = new SiteEntity { Id = Id(p.Customer + p.Site), CustomerId = Id(p.Customer), Name = p.Site, Street = street, AddressExtra = extra, Zip = zip, City = p.City, Country = "Deutschland", Phone = phone, Email = $"standort{i + 1}@{company.Domain}", IsHeadquarters = p.Main, Tags = p.Tags, InheritedTags = p.Tags, CreatedUtc = now.AddDays(-380) };
            site.Address = SiteInput.Line(site);
            tokens.Assign(site);
            db.Sites.Add(site);
            sites.Add(site);
            foreach (var (n, position) in (p.Main ? new[] { "Empfang" } : ["Standortleitung", "Schlüssel und Serverraum"]).Select((x, n) => (n, x)))
            {
                var (first, last) = DemoMachine.Person(i * 7 + n * 3 + 6);
                db.CustomerContacts.Add(new() { Id = Guid.CreateVersion7(), CustomerId = site.CustomerId, SiteId = site.Id, Name = $"{first} {last}", Position = position, Email = $"{DemoMachine.Account(first, last)}@{company.Domain}", Phone = phone, CreatedUtc = now.AddDays(-250) });
            }
            db.GeoPins.Add(new() { Scope = "site", TargetId = site.Id, Lat = p.Lat, Lon = p.Lon, Place = p.City, Country = "DE", By = DemoMode.UserName, AtUtc = now.AddDays(-90) });
        }
        void Net(CustomerEntity? customer, SiteEntity? site, string net, string text)
            => db.ExtraNetworks.Add(new() { Id = Guid.CreateVersion7(), CustomerId = customer?.Id, SiteId = site?.Id, Net = net, Description = text, By = DemoMode.UserName, CreatedUtc = now.AddDays(-20) });
        Net(customers.First(c => c.Name == "Demo Logistik AG"), null, "10.20.0.0/24", "Produktion");
        Net(customers.First(c => c.Name == "Demo Logistik AG"), null, "10.21.0.0/24", "Kameras");
        Net(null, sites.First(s => s.Name == "Zentrale Dortmund"), "10.30.0.0/24", "Telefone");
        foreach (var (name, color) in new[] { ("Wartungsvertrag", "#16a34a"), ("Sensibel", "#dc2626"), ("24/7", "#7c3aed"), ("Neu", "#0891b2"), ("Produktion", "#d97706"), ("Rechenzentrum", "#4f46e5"), ("Kritisch", "#dc2626"), ("Austausch geplant", "#ca8a04"), ("Kasse", "#0d9488"), ("Außendienst", (string?)null) })
            db.Tags.Add(new() { Key = TagEntity.KeyOf(name), Name = name, Color = color, CreatedUtc = now.AddDays(-300) });
        return (customers, sites);
    }

    private static void Fields(BastionDbContext db, World w)
    {
        var (contract, device) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        db.CustomFieldCategories.Add(new() { Id = contract, Name = "Vertrag", Position = 0, CreatedUtc = w.Now.AddDays(-250) });
        db.CustomFieldCategories.Add(new() { Id = device, Name = "Gerät", Position = 1, CreatedUtc = w.Now.AddDays(-250) });
        CustomFieldEntity Add(Guid category, string tech, string name, string type, string[] targets, int position, string[]? options = null, string[]? colors = null, string text = "", string[]? inherit = null)
        {
            var field = new CustomFieldEntity { Id = Id("field:" + tech), CategoryId = category, TechName = tech, Name = name, Type = type, Targets = [.. targets], Options = [.. options ?? []], OptionColors = [.. colors ?? []], InheritTo = [.. inherit ?? []], Position = position, Description = text, CreatedUtc = w.Now.AddDays(-250) };
            db.CustomFields.Add(field);
            return field;
        }
        void Set(CustomFieldEntity field, string scope, Guid target, string value)
        {
            db.CustomFieldValues.Add(new() { FieldId = field.Id, Scope = scope, TargetId = target, Value = value, UpdatedBy = w.Staff[0].Username, UpdatedUtc = w.Now.AddDays(-60) });
        }
        string[] all = ["server", "client", "mac", "linux", "netagent"];
        var level = Add(contract, "vertrag", "Vertragsart", "list", ["customer"], 0, ["Ohne", "Basis", "Rundum"], ["", "blau", "gruen"], "Bestimmt, wie schnell wir reagieren", all);
        var until = Add(contract, "vertrag_bis", "Vertrag läuft bis", "date", ["customer"], 1);
        var bought = Add(device, "anschaffung", "Anschaffung", "date", all, 0);
        var number = Add(device, "inventarnummer", "Inventarnummer", "text", all, 1, text: "Steht auf dem Aufkleber am Gerät");
        var room = Add(device, "raum", "Raum", "text", all, 2);
        foreach (var (c, i) in w.Customers.Select((c, i) => (c, i)))
        {
            Set(level, "customer", c.Id, c.Tags.Contains("Wartungsvertrag") ? "Rundum" : i % 2 == 0 ? "Basis" : "Ohne");
            Set(until, "customer", c.Id, w.Now.AddDays(60 + i * 97).ToString("yyyy-MM-dd"));
        }
        string[] rooms = ["Büro 1", "Büro 2", "Empfang", "Besprechung", "Werkstatt", "Lager"];
        foreach (var m in w.Machines)
        {
            Set(bought, "device", m.Id, w.Now.AddDays(-200 - m.Index * 37 % 1700).ToString("yyyy-MM-dd"));
            Set(number, "device", m.Id, $"INV-{2000 + m.Index}");
            Set(room, "device", m.Id, m.IsServer ? "Serverraum" : rooms[m.Index % rooms.Length]);
        }
    }

    private static void Assignments(BastionDbContext db, World w)
    {
        static string Filter(params object[] items) => JsonSerializer.Serialize(new { op = "and", items });
        static object If(string field, string cmp, string value) => new { field, cmp, value };
        AssignmentRuleEntity Add(string name, int priority, string filter, string[] tags, Guid[]? customers = null)
        {
            var rule = new AssignmentRuleEntity { Id = Id("rule:" + name), Name = name, Priority = priority, FilterJson = filter, Tags = [.. tags], AllCustomers = customers is null, CustomerIds = [.. customers ?? []], CreatedUtc = w.Now.AddDays(-120), UpdatedUtc = w.Now.AddDays(-14), CreatedBy = DemoMode.UserName };
            db.AssignmentRules.Add(rule);
            return rule;
        }
        Add("Alle Windows-Server", 10, Filter(If("class", "eq", "Server"), If("os", "contains", "Windows")), ["Server"]);
        Add("Linux-Server", 20, Filter(If("class", "eq", "Linux")), ["Server"]);
        Add("Notebooks", 30, Filter(If("laptop", "eq", "true")), []);
        Add("Domänencontroller", 5, Filter(If("role", "contains", "AD-Domain-Services")), ["Kritisch"]);
        Add("Geräte mit Kundendaten", 40, Filter(If("tags", "contains", "Sensibel")), []);
        Add("Arbeitsplätze Demo Logistik", 50, Filter(If("class", "eq", "Workstation")), [], [Id("Demo Logistik AG")]);

        // Zeigt „Wird verwendet in“ und „Verwendet selbst“.
        Add("Server ohne Domänencontroller", 15, Filter(If("rule", "eq", Id("rule:Alle Windows-Server").ToString()), If("rule", "neq", Id("rule:Domänencontroller").ToString())), ["Server"]);

        Patching(db, w);

        void Rule<T>(string kind, T rule) => db.ScopeRules.Add(new() { Kind = kind, Scope = ScopedRules<PasswordRule>.GlobalScope, Json = JsonSerializer.Serialize(rule, JsonSerializerOptions.Web) });
        Rule("passwords", new PasswordRule { Enabled = true, Days = 30 });
        Rule("groups", new GroupRule { Mode = GroupRule.Report, Admins = true, AdminList = [new(@".\bastion-admin")] });
        Rule("chat", new Chat.ChatRule { Enabled = true, SelfWrite = true });
    }

    /// <summary>Patch-Richtlinien und Sperr-Regeln (ab 0.98.0).</summary>
    private static void Patching(BastionDbContext db, World w)
    {
        void Policy(string name, string rule, int priority, Action<PatchPolicyEntity> change)
        {
            var p = PatchRules.Fresh();
            (p.Id, p.Name, p.Enabled, p.Priority, p.Rules, p.CreatedUtc, p.CreatedBy, p.UpdatedUtc, p.UpdatedBy) = (Id("patch:" + name), name, true, priority, [Id("rule:" + rule)], w.Now.AddDays(-60), DemoMode.UserName, w.Now.AddDays(-9), "k.probe");
            change(p);
            db.PatchPolicies.Add(p);
        }
        static string Only(params string[] severities) => PatchRules.ToJson(PatchRules.Severities.ToDictionary(s => s.Key, s => new PatchApproval(severities.Contains(s.Key) ? PatchRules.Allow : PatchRules.Ignore)));
        Policy("Domänencontroller am Samstag", "Domänencontroller", 100, p => (p.Times, p.Days, p.Restart, p.ApprovalsJson) = ([18 * 60], 32, PatchRules.Needed, Only(PatchRules.Critical, "important")));
        Policy("Server am zweiten Donnerstag", "Alle Windows-Server", 50, p => (p.Times, p.Repeat, p.Days, p.MonthWeek, p.Restart) = ([22 * 60, 60], MaintenanceWindows.Monthly, 8, 2, PatchRules.Needed));
        Policy("Arbeitsplätze mittags", "Arbeitsplätze Demo Logistik", 10, p =>
        {
            (p.Times, p.Days, p.Missed, p.AtBoot, p.Office, p.Restart) = ([12 * 60 + 30], 31, PatchRules.UntilNext, true, true, PatchRules.Ask);
            var approvals = PatchRules.Approvals(p);
            (approvals["moderate"], approvals["low"]) = (new(PatchRules.Allow, 7), new(PatchRules.Allow, 14));
            p.ApprovalsJson = PatchRules.ToJson(approvals);
        });
        Policy("Notebooks (in Vorbereitung)", "Notebooks", 20, p => p.Enabled = false);
        void Block(string name, string criterion, string value, string effect, string comment, Guid? customer = null) => db.PatchBlocks.Add(new() { Id = Id("block:" + name), Name = name, Criterion = criterion, Value = value, Effect = effect, Comment = comment, CustomerId = customer, CreatedUtc = w.Now.AddDays(-6), CreatedBy = "k.probe" });
        Block("Druckproblem nach .NET-Update", "kb", "KB5126710", "block", "Etiketten kommen leer aus dem Drucker. Nach dem nächsten Sammelupdate noch einmal testen.");
        Block("Treiber nur von Hand", "category", "Treiber", PatchRules.Manual, "", w.Customers.First(c => c.Name == "Demo Logistik AG").Id);
    }

    private static void Links(BastionDbContext db, World w)
    {
        void Add(string machine, string title, string url, string text) => db.DeviceLinks.Add(new() { Id = Guid.CreateVersion7(), AgentId = Id(machine), Title = title, Url = url, Description = text, CreatedUtc = w.Now.AddDays(-100) });
        Add("DO-PVE-01", "Proxmox-Oberfläche", "https://pve01.logistik.example:8006", "Nur im Netz der Zentrale");
        Add("DO-WEB-01", "Kundenportal", "https://portal.logistik.example", "Läuft auf diesem Server");
        Add("HAN-SRV-01", "Warenwirtschaft", "https://wawi.metallbau.example", "Hersteller-Support nur mit Vertragsnummer");
    }
}
