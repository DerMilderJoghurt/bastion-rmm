using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bastion.Server.ActiveDirectory;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.NetworkDevices;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Api;

/// <summary>Eine geprüfte, aber noch nicht ausgeführte Änderung (ab 0.94.0).</summary>
/// <param name="Key">Nur derselbe API-Key darf sie ausführen.</param>
/// <param name="Shown">Was der Benutzer davon sieht, ohne Kennwörter.</param>
/// <param name="Stamp">Der Stand, von dem der Plan ausging.</param>
/// <param name="Script">Stempel des Skripts, das der Plan startet.</param>
public sealed record McpPlan(string Id, Guid Key, Operation Operation, JsonObject Args, McpFile? File, DateTimeOffset Until, JsonObject Shown, string Text, string Stamp, string? Script = null);

/// <summary>Eine Datei, die ein Assistent mitgibt.</summary>
public sealed record McpFile(string Name, string ContentType, byte[] Content);

/// <summary>Merkt sich Pläne, bis sie ausgeführt sind oder ablaufen. Ein Neustart von Bastion verwirft sie.</summary>
public sealed class McpPlans(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private const int MaxPerKey = 50;
    private readonly ConcurrentDictionary<string, McpPlan> _open = new(StringComparer.Ordinal);

    public static string NewId() => "plan_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    public void Add(McpPlan plan)
    {
        var now = time.GetUtcNow();
        foreach (var old in _open.Values.Where(p => p.Until <= now)) _open.TryRemove(old.Id, out _);
        foreach (var old in _open.Values.Where(p => p.Key == plan.Key).OrderByDescending(p => p.Until).Skip(MaxPerKey - 1)) _open.TryRemove(old.Id, out _);
        _open[plan.Id] = plan;
    }

    public McpPlan? Find(string id, Guid key) => _open.TryGetValue(id, out var plan) && plan.Key == key && plan.Until > time.GetUtcNow() ? plan : null;

    /// <summary>Nimmt den Plan heraus. Er gilt nur einmal, auch wenn zwei Aufrufe gleichzeitig kommen.</summary>
    public bool Take(McpPlan plan) => _open.TryRemove(plan.Id, out _);
}

/// <summary>Sagt zu den Ids in einem Aufruf, was sich dahinter verbirgt. Ohne das könnte niemand einen Plan beurteilen.</summary>
public static partial class McpNames
{
    private const int MaxIds = 200;
    public sealed record Named(string Field, Guid Id, string? Type, string? Name, string? Where);
    private sealed record Found(Guid Id, string Type, string? Name, string? Where = null);

    [GeneratedRegex("passw|kennwort|secret|token|community|passphrase|^psk|psk$|^pin$|apikey|auth(key|pass)|priv(key|pass)|privatekey", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Secret();
    public static bool IsSecret(string field) => Secret().IsMatch(field);

    /// <summary>Die Angaben ohne Kennwörter.</summary>
    public static JsonNode? Masked(JsonNode? node, string field = "") => node switch
    {
        JsonValue v when IsSecret(field) && !(v.TryGetValue(out bool _) || v.ToString().Length == 0) => "••••••",
        JsonObject o => new JsonObject([.. o.Select(p => KeyValuePair.Create(p.Key, Masked(p.Value, IsSecret(field) ? field : p.Key)))]),
        JsonArray a => new JsonArray([.. a.Select(i => Masked(i, field))]),
        _ => node?.DeepClone(),
    };

    internal static IEnumerable<(string Field, Guid Id)> Ids(JsonNode? node, string field = "") => node switch
    {
        JsonObject o => o.SelectMany(p => Ids(p.Value, p.Key)),
        JsonArray a => a.SelectMany(i => Ids(i, field)),
        // Manche Listen stehen als ein Text mit Kommas da.
        JsonValue v when v.TryGetValue(out string? text) => text.Split(',', StringSplitOptions.TrimEntries).Select(t => (field, Guid.TryParse(t, out var id) ? id : Guid.Empty)).Where(t => t.Item2 != Guid.Empty),
        _ => [],
    };

    /// <summary>Namen zu allen Ids. Was der Key nicht sehen darf, bleibt namenlos.</summary>
    public static async Task<List<Named>> FindAsync(BastionDbContext db, EffectiveAccess access, JsonObject args, CancellationToken ct)
    {
        var given = Ids(args).DistinctBy(i => i.Id).Take(MaxIds).ToList();
        if (given.Count == 0) return [];
        var ids = given.Select(g => g.Id).ToList();
        var found = new List<Found>();
        found.AddRange(await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.DevicesView).Where(a => ids.Contains(a.Id)).Select(a => new Found(a.Id, "Gerät", a.Hostname, a.Site == null ? null : a.Site.Customer!.Name + ", " + a.Site.Name)).ToListAsync(ct));
        found.AddRange(await NetworkDeviceService.Filter(db.NetworkDevices.AsNoTracking(), access).Where(d => ids.Contains(d.Id)).Select(d => new Found(d.Id, "Netzwerkgerät", d.Name, d.Customer!.Name)).ToListAsync(ct));
        var customers = UserAccess.FilterCustomers(db.Customers.AsNoTracking(), access, Permissions.CustomersView);
        found.AddRange(await customers.Where(c => ids.Contains(c.Id)).Select(c => new Found(c.Id, "Kunde", c.Name, null)).ToListAsync(ct));
        found.AddRange(await db.Sites.AsNoTracking().Where(s => ids.Contains(s.Id) && customers.Any(c => c.Id == s.CustomerId)).Select(s => new Found(s.Id, "Standort", s.Name, s.Customer!.Name)).ToListAsync(ct));
        found.AddRange(await db.CustomerContacts.AsNoTracking().Where(k => ids.Contains(k.Id) && customers.Any(c => c.Id == k.CustomerId)).Select(k => new Found(k.Id, "Ansprechpartner", k.Name, null)).ToListAsync(ct));
        // Der Rest gehört keinem Kunden oder ließe sich hier nicht zuordnen. Den Namen erfährt nur, wer ohnehin alle Kunden sieht.
        if (found.Count < ids.Count && access.HasGlobal(Permissions.DevicesView))
        {
            found.AddRange(await db.Checks.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Check", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.CheckPackages.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Check-Paket", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.AssignmentRules.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Zuweisung", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.Templates.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Vorlage", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.MaintenanceWindows.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Wartungsfenster", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.CustomFields.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Eigenes Feld", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.CustomFieldCategories.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Kategorie", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.MikroTikTemplates.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Vorlage", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.FirewallTemplates.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Vorlage", x.Name, null)).ToListAsync(ct));
            // Mitgelieferte stehen erst in der Datenbank, wenn sie jemand geändert hat.
            found.AddRange(Firewalls.OpnSamples.Shipped.Concat(NetworkDevices.MikroTik.RosSamples.Shipped).Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Vorlage", Texts.Say(x.Name), null)));
        }
        // Nur freigegebene, andere kennt ein KI-Programm nicht.
        if (found.Count < ids.Count && access.HasAny(Permissions.CommandsView))
            found.AddRange(await db.AiCommands.AsNoTracking().Where(x => ids.Contains(x.Id) && x.AiAllowed).Select(x => new Found(x.Id, "KI-Befehl", x.Name, null)).ToListAsync(ct));
        if (found.Count < ids.Count && access.HasGlobal(Permissions.UsersView))
        {
            found.AddRange(await db.Users.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Benutzer", x.DisplayName == "" ? x.Username : x.DisplayName, null)).ToListAsync(ct));
            found.AddRange(await db.Roles.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "Rolle", x.Name, null)).ToListAsync(ct));
            found.AddRange(await db.ApiKeys.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "API-Key", x.Name, null)).ToListAsync(ct));
        }
        if (found.Count < ids.Count && access.HasGlobal(Permissions.ApiManageKeysView))
            found.AddRange(await db.McpConnections.AsNoTracking().Where(x => ids.Contains(x.Id)).Select(x => new Found(x.Id, "KI-Programm", x.Name + " (" + x.Target + ")", null)).ToListAsync(ct));
        var known = found.DistinctBy(f => f.Id).ToDictionary(f => f.Id);
        return [.. given.Select(g => known.TryGetValue(g.Id, out var f) ? new Named(g.Field, g.Id, Texts.Say(f.Type), f.Name, f.Where) : new Named(g.Field, g.Id, null, null, null))];
    }

    /// <summary>Konten, Gruppen, Ordner und Kennwortregeln einer Domäne stehen nur im Stand ihres Domänencontrollers (ab 0.103.0).</summary>
    public static async Task<List<Named>> FromDirectoryAsync(BastionDbContext db, AdDesk desk, EffectiveAccess access, JsonObject args, List<Named> names, CancellationToken ct)
    {
        if (!Guid.TryParse(args["id"]?.ToString(), out var device)) return names;
        var agent = await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, Permissions.Any.AdView).Where(a => a.Id == device).Select(a => new { a.Id }).FirstOrDefaultAsync(ct);
        if (agent is null) return names;
        var world = await desk.LoadAsync(agent.Id, ct, AdKinds.Base, AdKinds.Objects, AdKinds.Policies, AdKinds.Deleted);
        return [.. names.Select(n =>
        {
            if (n.Name is not null) return n;
            var key = n.Id.ToString("N");
            if (world.Tree is { } tree && tree.Find(key) is >= 0 and var i)
                return n with { Type = Texts.Say(AdObjectKinds.Title(tree[i].Kind)), Name = tree[i].Name, Where = tree[i].Parent >= 0 ? tree.Path(tree[i].Parent) : null };
            if (world.Deleted?.Items.FirstOrDefault(d => AdTree.Key(d.Id).Equals(key, StringComparison.OrdinalIgnoreCase)) is { } gone) return n with { Type = Texts.Say(AdObjectKinds.Title(gone.Kind)), Name = gone.Name, Where = Texts.Say("Papierkorb") };
            if (world.Base?.Rules.FirstOrDefault(r => AdTree.Key(r.Id).Equals(key, StringComparison.OrdinalIgnoreCase)) is { } rule) return n with { Type = Texts.Say("Kennwortregel"), Name = rule.Name };
            return world.Policies?.Items.FirstOrDefault(p => AdTree.Key(p.Id).Equals(key, StringComparison.OrdinalIgnoreCase)) is { } policy ? n with { Type = Texts.Say("Gruppenrichtlinie"), Name = policy.Name } : n;
        })];
    }
}
