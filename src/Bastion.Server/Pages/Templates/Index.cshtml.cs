using Bastion.Server.Search;
using Bastion.Server.Templates;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Templates;

/// <summary>Vorlagen für Zuweisungen und Check-Pakete (ab 0.83.0), Reiter neben beiden.</summary>
public sealed class IndexModel(TemplateStore store, UserAccess userAccess) : PageModel
{
    public IReadOnlyList<TemplateInfo> Rows { get; private set; } = [];
    /// <summary>Suchtext aus der Adresse. Die Seite filtert damit im Browser, die API bekommt nur <see cref="Found"/>.</summary>
    public string Q { get; private set; } = "";
    public IEnumerable<TemplateInfo> Found => Rows.Where(t => Finds(t, Q));
    /// <summary>Jedes Wort muss in Name, Beschreibung oder „Für“ vorkommen, wie auf der Seite.</summary>
    public static bool Finds(TemplateInfo t, string q)
        => SearchWords.Split(q).All(w => SearchWords.Finds($"{t.Name}\n{t.Hint}\n{Texts.Say(t.Kind == TemplateStore.Package ? "Check-Paket" : "Zuweisung")}", w));
    /// <summary>Arten, die der Benutzer ändern darf.</summary>
    public IReadOnlyList<string> Kinds { get; private set; } = [];
    public static string Link(string kind, string key) => $"/{(kind == TemplateStore.Package ? "check-packages" : "assignments")}/template/{key}";
    private string By => User.Identity?.Name ?? "";
    private static JsonResult Answer(bool ok, string message, object? extra = null) => new(new { ok, message = Texts.Say(message), extra });
    private async Task<bool> MayAsync(string? kind, CancellationToken ct) => kind is TemplateStore.Package or TemplateStore.Assignment && (await userAccess.GetAsync(ct)).HasGlobal(TemplateStore.Permission(kind));

    public async Task<IActionResult> OnGetAsync(string? q, CancellationToken ct)
    {
        Q = (q ?? "").Trim();
        var access = await userAccess.GetAsync(ct);
        Kinds = [.. new[] { TemplateStore.Assignment, TemplateStore.Package }.Where(k => access.HasGlobal(TemplateStore.Permission(k)))];
        if (Kinds.Count == 0) return Forbid();
        foreach (var kind in Kinds) Rows = [.. Rows, .. (await store.ListAsync(kind, ct, gone: true)).Where(t => t.Key != "empty")];
        return Page();
    }

    public async Task<IActionResult> OnPostCreateAsync(string? kind, string? name, string? hint, CancellationToken ct)
    {
        if (!await MayAsync(kind, ct)) return Forbid();
        var (row, problem) = await store.CreateAsync(kind!, name, hint, null, By, ct);
        return row is null ? Answer(false, problem!) : Answer(true, "Angelegt.", new { href = Link(kind!, row.Id.ToString()) });
    }

    /// <summary>„Als Vorlage speichern“ an einer Zuweisung oder einem Paket.</summary>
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
