using Bastion.Server.Ai;
using Bastion.Server.Customers;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Einen KI-Anbieter einrichten (ab 0.113.0).</summary>
[RequirePermission(Permissions.SettingsAiView, global: true, Change = Permissions.SettingsAi)]
public sealed class AiProviderModel(BastionDbContext db, AiStore store, AiClient client, AuditLog audit, TimeProvider time) : PageModel
{
    /// <summary>null = neu.</summary>
    public Guid? Id { get; private set; }
    public string Name { get; private set; } = "";
    public AiTemplate Template { get; private set; } = AiTemplate.Of(null);
    public AiConfig Config { get; private set; } = new();
    public string? Error { get; private set; }

    public IActionResult OnGet(string id, string? template)
    {
        if (Guid.TryParse(id, out var known))
        {
            if (store.Find(known) is not { } row) return Redirect("/settings/ai");
            (Id, Name, Template, Config) = (known, row.Name, AiTemplate.Of(row.Template), AiStore.Read(row));
            return Page();
        }
        Template = AiTemplate.Of(template);
        (Name, Config) = (Template.Key == "other" ? "" : Template.Name, new(Template.Address, Room: Template.Key is "ollama" or "lmstudio" ? 32_000 : 100_000));
        return Page();
    }

    private static string Text(string? value, int max) => Validation.Clean(value ?? "", max).Trim();
    private static string[] Lines(string? text) => [.. (text ?? "").Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => Validation.Clean(l, 200)).Where(l => l.Length > 0).Distinct().Take(100)];

    /// <summary>Preise je Modell, nur für die eingetragenen Modelle.</summary>
    internal static Dictionary<string, AiPrice> Prices(string? json, IReadOnlyCollection<string> models)
    {
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, AiPrice>>(string.IsNullOrWhiteSpace(json) ? "{}" : json, System.Text.Json.JsonSerializerOptions.Web) ?? [])
                .Where(p => models.Contains(p.Key) && p.Value is { In: >= 0 and <= 100_000, Out: >= 0 and <= 100_000, Cached: null or (>= 0 and <= 100_000) }).ToDictionary();
        }
        catch (System.Text.Json.JsonException) { return []; }
    }

    /// <summary>Adresse und Schlüssel aus dem Formular. Zu einer anderen Adresse geht der gespeicherte Schlüssel nie von selbst mit.</summary>
    private (string Address, string Secret) Given(string? address, string? secret)
    {
        var to = Template.Fixed ? Template.Address : Text(address, 500).TrimEnd('/');
        return (to, secret?.Trim() is { Length: > 0 and <= 2000 } fresh ? store.Seal(fresh) : to.Equals(Config.Address, StringComparison.OrdinalIgnoreCase) ? Config.Secret : "");
    }

    /// <summary>Die Liste der Modelle vom Anbieter, für den Knopf neben dem Feld.</summary>
    public async Task<IActionResult> OnPostModelsAsync(string id, string? template, string? address, string? secret, CancellationToken ct)
    {
        if (OnGet(id, template) is RedirectResult) return NotFound();
        var (to, key) = Given(address, secret);
        var config = new AiConfig(to, key) { Models = ["-"] };
        if (config.Problem(Template) is { } problem) return new JsonResult(new { error = Texts.Say(problem) });
        try { return new JsonResult(new { models = await client.ModelsAsync(Template, to, store.Open(config), ct) }); }
        catch (AiException ex) { return new JsonResult(new { error = Texts.Say(ex.Message) }); }
    }

    public async Task<IActionResult> OnPostAsync(string id, string? template, string? name, string? address, string? secret, string? models, int room, string? prices, bool hide, CancellationToken ct)
    {
        if (OnGet(id, template) is RedirectResult back) return back;
        var row = Id is { } known ? await db.AiProviders.FirstOrDefaultAsync(p => p.Id == known, ct) : null;
        var (to, key) = Given(address, secret);
        (Name, Config) = (Text(name, 60), new AiConfig(to, key, room) { Models = Lines(models), Hide = hide });
        Config = Config with { Prices = Prices(prices, Config.Models) };
        Error = Name.Length == 0 ? "Bitte einen Namen eintragen." : await db.AiProviders.AnyAsync(p => p.Name == Name && p.Id != Id, ct) ? "Diesen Namen gibt es schon." : Config.Problem(Template);
        if (Error is not null) return Page();
        // Neu heißt gleich eingeschaltet. Benutzen kann ihn trotzdem erst jemand, wenn der KI-Chat an ist.
        if (row is null) db.AiProviders.Add(row = new() { Id = Guid.NewGuid(), Template = Template.Key, Enabled = true, CreatedUtc = time.GetUtcNow(), Order = store.All.Count });
        (row.Name, row.ConfigJson) = (Name, AiStore.Write(Config));
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(db, ct);
        await audit.WriteAsync("settings.ai.provider", Name, (Id is null ? "angelegt" : "geändert") + $", {Template.Name}, {Config.Address}, Modelle: {string.Join(", ", Config.Models.Take(10))}, Kundendaten verbergen: {(Config.Hide ? "ein" : "aus")}", ct);
        TempData["Message"] = "Gespeichert.";
        return Redirect("/settings/ai");
    }
}
