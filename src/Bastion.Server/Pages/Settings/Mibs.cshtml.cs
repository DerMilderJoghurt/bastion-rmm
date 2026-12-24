using Bastion.Server.Data;
using Bastion.Server.Snmp;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Hochgeladene MIB-Dateien, aus denen die Namen der SNMP-Werte kommen (ab 0.70.4).</summary>
[RequirePermission(Permissions.SettingsManage, global: true), RequestSizeLimit(MibLibrary.MaxRequest), RequestFormLimits(MultipartBodyLengthLimit = MibLibrary.MaxRequest)]
public sealed class MibsModel(BastionDbContext db, MibLibrary mibs, AuditLog audit) : PageModel
{
    private const string Target = "SNMP-MIBs";

    public sealed record MibRow(string Module, string File, DateTimeOffset At, string By, MibStatus Status);
    public IReadOnlyList<MibRow> Rows { get; private set; } = [];
    [TempData] public string? Message { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var known = mibs.Index.Modules;
        Rows = [.. (await db.Mibs.AsNoTracking().OrderBy(m => m.Module).Select(m => new { m.Module, m.FileName, m.UploadedUtc, m.UploadedBy }).ToListAsync(ct))
            .Select(m => new MibRow(m.Module, m.FileName, m.UploadedUtc, m.UploadedBy, known.GetValueOrDefault(m.Module) ?? new(0, [], 0)))];
    }

    /// <summary>Symbole eines Moduls: Name, Art, Nummer, Beschreibung.</summary>
    public IActionResult OnGetSymbols(string module)
    {
        var nodes = mibs.Index.Of(module);
        var keys = nodes.SelectMany(n => n.Index).Select(i => i.Replace("IMPLIED ", "")).ToHashSet(StringComparer.Ordinal);
        return new JsonResult(nodes.Select(n => new[] { n.Name, SnmpFormat.Type(n, keys.Contains(n.Name)), n.Oid, n.Description ?? "" }));
    }

    /// <param name="replace">Vorhandene Module ersetzen. Ohne kommt zuerst eine Rückfrage und nichts wird gespeichert.</param>
    public async Task<IActionResult> OnPostUploadAsync(List<IFormFile> files, bool replace, CancellationToken ct)
    {
        if (files.Count == 0) return new JsonResult(new { ok = false, message = "Es ist keine Datei angekommen." });
        var (read, existing) = await mibs.AddAsync(db, files.Select(f => (Path.GetFileName(f.FileName), (Func<Stream>)f.OpenReadStream)), replace, User.Identity?.Name ?? "", ct);
        var added = read.Where(r => r.Module is not null).Select(r => r.Module!).Distinct(StringComparer.Ordinal).ToList();
        if (existing.Count == 0 && added.Count > 0) await audit.WriteAsync("settings.mibs", Target, $"Hochgeladen: {Names(added)}", ct);
        // Was noch fehlt, steht nach dem Hochladen gleich in der Meldung.
        var missing = existing.Count > 0 ? [] : added.SelectMany(m => mibs.Index.Modules.GetValueOrDefault(m)?.Missing ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return new JsonResult(new { ok = true, existing, added, missing, errors = read.Where(r => r.Error is not null).Select(r => r.File.Length > 0 ? $"{r.File}: {r.Error}" : r.Error) });
    }

    private static string Names(IReadOnlyList<string> modules) => string.Join(", ", modules.Take(10)) + (modules.Count > 10 ? $" und {modules.Count - 10} weitere" : "");

    public async Task<IActionResult> OnPostDeleteAsync(string module, CancellationToken ct)
    {
        if (!await mibs.RemoveAsync(db, module, ct)) return NotFound();
        await audit.WriteAsync("settings.mibs", Target, $"Gelöscht: {module}", ct);
        Message = $"{module} gelöscht.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostReadAsync(string module, CancellationToken ct)
    {
        await mibs.LoadAsync(db, ct);
        Message = mibs.Index.Modules.TryGetValue(module, out var status) ? $"{module} neu eingelesen, {Numbers.De(status.Symbols)} Symbole." : $"{module} lässt sich nicht mehr lesen.";
        return RedirectToPage();
    }
}
