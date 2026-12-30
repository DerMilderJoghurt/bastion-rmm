using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Api;
using Bastion.Server.CustomFields;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Languages;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Workflows;

/// <summary>Gerät eines Laufs, mit oder ohne Agent.</summary>
/// <param name="Cloud">Kein Gerät, sondern ein Microsoft 365, dessen Check einen Alarm gemeldet hat.</param>
public sealed record WorkflowDevice(Guid Id, bool Network, string Name, Guid? SiteId, string Site, Guid? CustomerId, string Customer, bool Cloud = false)
{
    /// <summary>Seite in Bastion.</summary>
    public string Link => $"{(Cloud ? "/m365/" : Network ? "/network-devices/" : "/devices/")}{Id}";
    /// <summary>Darf ihn der Benutzer sehen?</summary>
    public bool Seen(EffectiveAccess access) => access.Has(Cloud ? Permissions.M365View : Permissions.DevicesView, CustomerId);
    public string Place => string.Join(", ", new[] { Customer, Site }.Where(x => x.Length > 0));

    public static async Task<WorkflowDevice?> LoadAsync(BastionDbContext db, Guid id, CancellationToken ct) => (await LoadAsync(db, [id], ct)).GetValueOrDefault(id);

    public static async Task<Dictionary<Guid, WorkflowDevice>> LoadAsync(BastionDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var own = await db.Agents.AsNoTracking().Where(a => ids.Contains(a.Id) && a.RemovalRequestedUtc == null).Select(a => new { a.Id, a.Hostname, a.SiteId, Site = a.Site!.Name, Customer = (Guid?)a.Site.CustomerId, CustomerName = a.Site.Customer!.Name }).ToListAsync(ct);
        var other = own.Count == ids.Count ? [] : await db.NetworkDevices.AsNoTracking().Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.Name, d.SiteId, Site = d.Site!.Name, d.CustomerId, CustomerName = d.Customer!.Name }).ToListAsync(ct);
        var clouds = own.Count + other.Count == ids.Count ? [] : await db.M365Tenants.AsNoTracking().Where(t => ids.Contains(t.Id)).Select(t => new { t.Id, t.Name, t.CustomerId, CustomerName = t.Customer!.Name }).ToListAsync(ct);
        return own.Select(a => new WorkflowDevice(a.Id, false, a.Hostname, a.SiteId, a.Site ?? "", a.Customer, a.CustomerName ?? ""))
            .Concat(other.Select(d => new WorkflowDevice(d.Id, true, d.Name, d.SiteId, d.Site ?? "", d.CustomerId, d.CustomerName ?? "")))
            .Concat(clouds.Select(t => new WorkflowDevice(t.Id, false, t.Name, null, "", t.CustomerId, t.CustomerName ?? "", true))).ToDictionary(d => d.Id);
    }
}

/// <summary>Ein Lauf während seiner Schritte: Gerät, Werte für Platzhalter und die Anmeldung, mit der Bastion die Funktionen aufruft.</summary>
public sealed class WorkflowContext
{
    public const string ActorPrefix = "Workflow: ";

    public required BastionDbContext Db { get; init; }
    public required WorkflowRunEntity Run { get; init; }
    public required WorkflowData Data { get; init; }
    public required WorkflowDevice? Device { get; init; }
    public required UserEntity Owner { get; init; }
    public required EffectiveAccess Access { get; init; }
    public required ApiRunner Api { get; init; }
    public required WorkflowVault Vault { get; init; }
    public required TimeProvider Time { get; init; }

    private Dictionary<string, string>? _known;

    /// <summary>Werte des Geräts, einmal je Schritt gelesen.</summary>
    public async Task ReadAsync(CancellationToken ct)
    {
        var now = Time.GetLocalNow();
        var de = CultureInfo.GetCultureInfo("de-DE");
        Dictionary<string, string> v = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Workflow"] = Run.Name, ["Auslöser"] = Run.Reason, ["Datum"] = now.ToString("dd.MM.yyyy", de), ["Uhrzeit"] = now.ToString("HH:mm", de), ["Fehler"] = Data.Error ?? "", ["Gestartet von"] = Run.By,
            ["Gerät"] = Run.Device, ["Kunde"] = "", ["Standort"] = "", ["Gerät.Id"] = "", ["Kunde.Id"] = "", ["Standort.Id"] = "", ["Betriebssystem"] = "", ["Benutzer"] = "", ["IP"] = "",
            ["Check"] = "", ["Meldung"] = "", ["Name"] = "", ["Vorher"] = "", ["Nachher"] = "",
        };
        if (Device is { } d)
        {
            (v["Gerät"], v["Kunde"], v["Standort"], v["Gerät.Id"], v["Kunde.Id"], v["Standort.Id"]) = (d.Name, d.Customer, d.Site, d.Id.ToString(), d.CustomerId?.ToString() ?? "", d.SiteId?.ToString() ?? "");
            if (d.Network)
            {
                var row = await Db.NetworkDevices.AsNoTracking().Where(x => x.Id == d.Id).Select(x => new { x.Ip, x.Host }).FirstOrDefaultAsync(ct);
                v["IP"] = row?.Ip ?? row?.Host ?? "";
            }
            else if (await Db.Agents.AsNoTracking().Where(a => a.Id == d.Id).Select(a => new { a.OsDescription, a.LastUser, a.NetworkJson, a.SerialNumber, a.Manufacturer, a.Model }).FirstOrDefaultAsync(ct) is { } a)
                (v["Betriebssystem"], v["Benutzer"], v["IP"], v["Seriennummer"], v["Modell"]) = (a.OsDescription, a.LastUser ?? "", Pages.IndexModel.LanIp(a.NetworkJson) ?? "", a.SerialNumber ?? "", $"{a.Manufacturer} {a.Model}".Trim());
            var today = new DateTimeOffset(now.Date, now.Offset).ToUniversalTime();
            v["Lauf.HeuteAmGerät"] = (await Db.WorkflowRuns.CountAsync(r => r.WorkflowId == Run.WorkflowId && r.DeviceId == d.Id && r.ParentId == null && r.StartedUtc >= today && r.State != WorkflowRunEntity.Nothing, ct)).ToString(CultureInfo.InvariantCulture);
            var places = new[] { d.Id, d.SiteId ?? Guid.Empty, d.CustomerId ?? Guid.Empty };
            var values = await Db.CustomFieldValues.AsNoTracking().Where(x => places.Contains(x.TargetId)).ToListAsync(ct);
            if (values.Count > 0)
            {
                var fields = await Db.CustomFields.AsNoTracking().Where(f => f.Type != "password").ToListAsync(ct);
                var users = fields.Exists(f => f.Type == "user") ? await CustomFieldService.UsersAsync(Db, ct) : null;
                foreach (var f in fields)
                    if (places.Select(p => values.Find(x => x.FieldId == f.Id && x.TargetId == p)?.Value).FirstOrDefault(x => x is { Length: > 0 }) is { } value) v["Feld." + f.Name] = CustomFieldRules.Display(f, value, users);
            }
        }
        foreach (var (key, value) in Data.Trigger) v[key] = value;
        foreach (var (key, value) in Data.Variables) v["Variable." + key] = value;
        foreach (var (key, value) in Data.Input) v["Eingabe." + key] = value;
        foreach (var (key, value) in Data.Results) v["Ergebnis." + key] = value;
        _known = v;
    }

    public string? Value(string name)
    {
        if (_known!.TryGetValue(name, out var value)) return value;
        if (name.StartsWith("Eingabe.", StringComparison.OrdinalIgnoreCase) && Data.Secret.Keys.Any(k => k.Equals(name[8..], StringComparison.OrdinalIgnoreCase))) return WorkflowVault.Stars;
        // Nicht gesetzt heißt leer, nur Unbekanntes bleibt als Text stehen.
        if (name.StartsWith("Ergebnis.", StringComparison.OrdinalIgnoreCase))
        {
            var (key, path) = name[9..].IndexOf('.') is var dot && dot > 0 ? (name[9..(9 + dot)], name[(10 + dot)..]) : (name[9..], "");
            return path.Length > 0 && _known.TryGetValue("Ergebnis." + key, out var json) ? WorkflowText.Inside(json, path) ?? "" : "";
        }
        return name.StartsWith("Feld.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Eingabe.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Variable.", StringComparison.OrdinalIgnoreCase) ? "" : null;
    }

    public string Fill(string? text, WorkflowText.Target target = WorkflowText.Target.Plain) => WorkflowText.Fill(text ?? "", Value, target);

    /// <summary>Nur für Kennwortfelder: Der Text ist genau eine Eingabe vom Typ Kennwort.</summary>
    /// <returns>null = die Eingabe fehlt oder ist nicht mehr lesbar.</returns>
    public string? Secret(string? text)
    {
        if (WorkflowText.Names(text ?? "").ToList() is not [var name] || (text ?? "").Trim() != "{" + name + "}" || !name.StartsWith("Eingabe.", StringComparison.OrdinalIgnoreCase)) return null;
        var key = Data.Secret.Keys.FirstOrDefault(k => k.Equals(name[8..], StringComparison.OrdinalIgnoreCase));
        return key is null ? null : Vault.Open(Data.Secret[key]);
    }

    private HttpContext? _http;
    private HttpContext Http => _http ??= Identity(Owner, Run.Name);

    /// <summary>Angemeldet als der, dem der Workflow gehört. Im Protokoll steht der Workflow, die Rechte sind die des Benutzers.</summary>
    public static HttpContext Identity(UserEntity owner, string name)
    {
        var who = ActorPrefix + name;
        if (who.Length > 64) who = who[..63] + "…";
        var http = new DefaultHttpContext { User = new(new ClaimsIdentity([new(ClaimTypes.Name, who), new(UserAccess.UserIdClaim, owner.Id.ToString()), new(UserAccess.StampClaim, owner.SecurityStamp), new("bastion:display", who)], "Workflow")) };
        http.Request.Scheme = "https";
        http.Request.Host = new("bastion");
        return http;
    }
    public string Actor => Http.User.Identity!.Name!;

    /// <summary>Ruft eine Funktion von Bastion auf, mit allen Prüfungen und dem Eintrag im Protokoll wie beim Klick.</summary>
    public async Task<(bool Ok, string Message, JsonNode? Json)> CallAsync(string id, JsonObject args, CancellationToken ct)
    {
        if (Operations.Rest.FirstOrDefault(o => o.Id == id) is not { } op) return (false, $"Die Funktion „{id}“ gibt es nicht.", null);
        var result = await Api.RunAsync(Http, op, args, [], ct);
        if (result.File is { } file) await file.Content.DisposeAsync();
        var said = result.Json is JsonObject o ? (result.Ok ? o["message"] : o["error"]) is JsonValue v && v.TryGetValue(out string? s) ? s : "" : "";
        return (result.Ok, said.Length > 0 || result.Ok ? said : ApiRunner.Denied, result.Json);
    }

    public Task<(bool Ok, string Message, JsonNode? Json)> CallAsync(string id, CancellationToken ct, params (string Key, JsonNode? Value)[] args)
    {
        var o = new JsonObject();
        foreach (var (key, value) in args) if (value is not null) o[key] = value;
        return CallAsync(id, o, ct);
    }

    /// <summary>Die Zeilen einer Liste, egal wie tief die Seite sie verpackt.</summary>
    public static IEnumerable<JsonObject> Rows(JsonNode? json, params string[] names)
    {
        while (true)
        {
            if (json is JsonArray list) return list.OfType<JsonObject>();
            if (json is not JsonObject o) return [];
            if (names.Select(n => o[n]).FirstOrDefault(n => n is JsonArray) is JsonArray found) return found.OfType<JsonObject>();
            json = o["data"];
        }
    }
    public static string Text(JsonObject o, string key) => o[key] is JsonValue v ? v.ToString() : "";

    /// <summary>Läuft für dieses Gerät gerade eine Wartung, und wann beginnt sonst die nächste geplante?</summary>
    public async Task<(bool Now, DateTimeOffset? Next)> WindowAsync(MaintenanceService maintenance, CancellationToken ct)
    {
        var now = Time.GetUtcNow();
        if (Device is not { } d) return (true, null);
        var customer = d.CustomerId is { } c ? await Db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == c, ct) : null;
        var site = d.SiteId is { } s ? await Db.Sites.AsNoTracking().FirstOrDefaultAsync(x => x.Id == s, ct) : null;
        IMaintainable? own = d.Network ? await Db.NetworkDevices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.Id, ct) : await Db.Agents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == d.Id, ct);
        if (Maintenance.For(own, site, customer, now).Count > 0) return (true, null);
        var windows = await Db.MaintenanceWindows.AsNoTracking().Include(w => w.Devices).Where(w => w.EndedUtc == null && w.Enabled).ToListAsync(ct);
        var devices = await maintenance.DevicesAsync(Db, Db.Agents.Where(a => a.Id == d.Id), Db.NetworkDevices.Where(n => n.Id == d.Id), ct);
        var next = windows.SelectMany(w => MaintenanceWindows.Members(w, devices).Select(m => MaintenanceWindows.Next(w, m.Zone, now))).Where(t => t is not null).Min();
        return (false, next);
    }
}
