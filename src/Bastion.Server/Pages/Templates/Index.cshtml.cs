using System.Text.Json.Nodes;
using Bastion.Server.Assignments;
using Bastion.Server.Checks;
using Bastion.Server.Commands;
using Bastion.Server.Search;
using Bastion.Server.Templates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Templates;

/// <summary>Vorlagen für Zuweisungen, Check-Pakete (ab 0.83.0) und KI-Befehle (ab 0.97.2).</summary>
public sealed class IndexModel(TemplateStore store, UserAccess userAccess) : PageModel
{
    public IReadOnlyList<TemplateInfo> Rows { get; private set; } = [];
    /// <summary>Suchtext aus der Adresse. Die Seite filtert damit im Browser, die API bekommt nur <see cref="Found"/>.</summary>
    public string Q { get; private set; } = "";
    public IEnumerable<TemplateInfo> Found => Rows.Where(t => Finds(t, Q));
    /// <summary>Jedes Wort muss in Name, Beschreibung oder „Für“ vorkommen, wie auf der Seite.</summary>
    public static bool Finds(TemplateInfo t, string q)
        => SearchWords.Split(q).All(w => SearchWords.Finds($"{t.Name}\n{t.Hint}\n{Texts.Say(TemplateStore.Label(t.Kind))}", w));
    /// <summary>Arten, die der Benutzer ändern darf.</summary>
    public IReadOnlyList<string> Kinds { get; private set; } = [];
    public static string Link(string kind, string key) => kind == TemplateStore.Command ? $"/ai-commands?template={key}" : $"/{(kind == TemplateStore.Package ? "check-packages" : "assignments")}/template/{key}";
    private string By => User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    private async Task<bool> MayAsync(string? kind, CancellationToken ct) => kind is not null && TemplateStore.Kinds.Contains(kind) && (await userAccess.GetAsync(ct)).HasGlobal(TemplateStore.Permission(kind));

    public async Task<IActionResult> OnGetAsync(string? q, CancellationToken ct)
    {
        Q = (q ?? "").Trim();
        var access = await userAccess.GetAsync(ct);
        var seen = TemplateStore.Kinds.Where(k => access.HasGlobal(TemplateStore.ViewPermission(k))).ToList();
        if (seen.Count == 0) return Forbid();
        Kinds = [.. seen.Where(k => access.HasGlobal(TemplateStore.Permission(k)))];
        foreach (var kind in seen) Rows = [.. Rows, .. (await store.ListAsync(kind, ct, gone: true)).Where(t => t.Key != "empty")];
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(string? kind, string? name, string? hint, CancellationToken ct)
    {
        if (!await MayAsync(kind, ct)) return Forbid();
        var (row, problem) = await store.CreateAsync(kind!, name, hint, null, By, ct);
        return row is null ? Answer(false, problem!) : Answer(true, "Angelegt.", new { href = Link(kind!, row.Id.ToString()) });
    }

    /// <summary>Eine Vorlage mit ihrem Inhalt, wie ihn die Editoren kennen.</summary>
    public async Task<IActionResult> OnGetContentAsync(string? kind, string key, CancellationToken ct)
    {
        if (kind is null || !TemplateStore.Kinds.Contains(kind) || !(await userAccess.GetAsync(ct)).HasGlobal(TemplateStore.ViewPermission(kind))) return Forbid();
        if (await store.FindAsync(kind!, key, ct) is not var (name, hint, json)) return NotFound();
        var content = JsonNode.Parse(json) as JsonObject ?? [];
        (content["name"], content["description"]) = (name, hint);
        return new JsonResult(new { kind, key, content });
    }

    // ---- Inhalt speichern, für die API und das Fenster „KI-Befehl“ ----
    private static JsonResult Saved(string? problem) => problem is null ? Answer(true, "Gespeichert.") : Answer(false, problem);

    public async Task<IActionResult> OnPostPackageAsync(string key, [FromBody] CheckPackageState input, CancellationToken ct)
        => await MayAsync(TemplateStore.Package, ct) ? Saved(await store.SaveAsync(key, input, By, ct)) : Forbid();

    public async Task<IActionResult> OnPostAssignmentAsync(string key, [FromBody] AssignmentState input, CancellationToken ct)
        => await MayAsync(TemplateStore.Assignment, ct) ? Saved(await store.SaveAsync(key, input, By, ct)) : Forbid();

    /// <param name="key">null = neue Vorlage.</param>
    public async Task<IActionResult> OnPostCommandAsync(string? key, string? name, string? description, string? windowsShell, string? windows, string? linux, string? mac, bool? changes, int? seconds, CancellationToken ct)
    {
        if (!await MayAsync(TemplateStore.Command, ct)) return Forbid();
        var (saved, problem) = await store.SaveAsync(string.IsNullOrEmpty(key) ? null : key, new AiCommandInput(name, description, windowsShell, windows, linux, mac, changes ?? true, seconds, false), By, ct);
        return saved is null ? Answer(false, problem!) : Answer(true, "Gespeichert.", new { key = saved });
    }

    /// <summary>„Als Vorlage speichern“ an einer Zuweisung, einem Paket oder einem KI-Befehl.</summary>
    public async Task<IActionResult> OnPostFromAsync(string? kind, Guid id, string? name, CancellationToken ct)
    {
        if (!await MayAsync(kind, ct)) return Forbid();
        var (row, problem) = await store.FromAsync(kind!, id, name, null, By, ct);
        return row is null ? Answer(false, problem!) : Answer(true, "Als Vorlage gespeichert.", new { href = Link(kind!, row.Id.ToString()) });
    }

    public async Task<IActionResult> OnPostRenameAsync(string? kind, string key, string? name, string? hint, CancellationToken ct)
    {
        if (!await MayAsync(kind, ct)) return Forbid();
        return await store.SaveAsync(kind!, key, name, hint ?? "", null, By, ct) is { } problem ? Answer(false, problem) : Answer(true, "Gespeichert.");
    }

    public async Task<IActionResult> OnPostDuplicateAsync(string? kind, string key, CancellationToken ct)
    {
        if (!await MayAsync(kind, ct)) return Forbid();
        if (await store.FindAsync(kind!, key, ct) is not var (name, hint, json)) return Answer(false, "Die Vorlage gibt es nicht mehr.");
        for (var n = 1; ; n++)
        {
            var end = n == 1 ? " (Kopie)" : $" (Kopie {n})";
            var (row, problem) = await store.CreateAsync(kind!, name[..Math.Min(name.Length, 100 - end.Length)] + end, hint, json, By, ct);
            if (row is not null) return Answer(true, "Kopiert.", new { href = Link(kind!, row.Id.ToString()) });
            if (n == 50) return Answer(false, problem!);
        }
    }

    public async Task<IActionResult> OnPostResetAsync(string? kind, string key, CancellationToken ct)
        => !await MayAsync(kind, ct) ? Forbid() : await store.ResetAsync(kind!, key, ct) ? Answer(true, "Das Original gilt wieder.") : Answer(false, "Die Vorlage gibt es nicht mehr.");

    public async Task<IActionResult> OnPostDeleteAsync(string? kind, string key, CancellationToken ct)
        => !await MayAsync(kind, ct) ? Forbid() : await store.DeleteAsync(kind!, key, By, ct) is { } name ? Answer(true, $"„{name}“ gelöscht.") : Answer(false, "Die Vorlage gibt es nicht mehr.");
}
