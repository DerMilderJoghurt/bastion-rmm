using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>„Sprache &amp; Zeit“: Standardsprache, Schreibweise des Datums und Sprachdateien (ab 0.73.0), dazu die Zeitzonen (ab 0.97.0).</summary>
[RequirePermission(Permissions.SettingsLanguageView, global: true, Change = Permissions.SettingsLanguage), RequestSizeLimit(LanguageStore.MaxFile + 65536)]
public sealed class LanguageModel(BastionDbContext db, LanguageStore store, AuditLog audit) : PageModel
{
    public LanguageStore Store => store;
    public IReadOnlyList<LanguageState> States { get; private set; } = [];
    [TempData] public string? Message { get; set; }
    [TempData] public bool Problem { get; set; }

    public void OnGet() => States = [.. store.All.Select(store.State)];

    /// <param name="code">Ohne Kennung kommt eine leere Vorlage.</param>
    public IActionResult OnGetFile(string? code)
        => store.Export(string.IsNullOrEmpty(code) ? null : code) is { } json ? File(json, "application/json", $"bastion-{(string.IsNullOrEmpty(code) ? "vorlage" : code)}.json") : NotFound();

    public async Task<IActionResult> OnPostAsync(string? language, string? dates, CancellationToken ct)
    {
        dates ??= "";
        if (!store.IsValidDefault(language, dates)) return BadRequest();
        var changes = new List<string>();
        if (store.Default != language) changes.Add($"Sprache: {NameOf(store.Default)} → {NameOf(language!)}");
        if (store.DefaultDates != dates) changes.Add($"Datum: {DatesOf(store.DefaultDates)} → {DatesOf(dates)}");
        if (changes.Count > 0)
        {
            await store.SaveAsync(db, language!, dates, ct);
            await audit.WriteAsync("settings.language", null, string.Join(", ", changes), ct);
        }
        Message = "Gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Zeitzone des Servers (bis 0.96.1 unter „Allgemein“).</summary>
    public async Task<IActionResult> OnPostZoneAsync(string? timezone, CancellationToken ct)
    {
        if (!ServerTimeZone.IsValid(timezone)) return BadRequest();
        var old = ServerTimeZone.Current;
        await ServerTimeZone.SaveAsync(db, timezone!, ct);
        if (old != timezone) await audit.WriteAsync("settings.general", null, $"Zeitzone: {old} → {timezone}", ct);
        Message = "Zeitzone gespeichert.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUploadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return Fail("Es ist keine Datei angekommen.");
        if (file.Length > LanguageStore.MaxFile) return Fail("Die Datei ist zu groß.");
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        var (read, error, skipped) = LanguageStore.Check(buffer.ToArray());
        if (read is null) return Fail(error!);
        await store.UploadAsync(db, read, User.Identity?.Name ?? "", ct);
        await audit.WriteAsync("settings.language", null, $"Sprachdatei hochgeladen: {read.Name} ({read.Language}), {Numbers.De(read.Texts.Count)} Texte", ct);
        Problem = skipped.Count > 0;
        Message = $"{read.Name} hochgeladen, {Numbers.De(read.Texts.Count)} Texte übernommen." + (skipped.Count == 0 ? "" : $" {Numbers.De(skipped.Count)} nicht: Den deutschen Text gibt es nicht mehr, ein Platzhalter fehlt oder es steht HTML darin. Zum Beispiel „{(skipped[0].Length > 80 ? skipped[0][..80] + " …" : skipped[0])}“.");
        return RedirectToPage();
        IActionResult Fail(string text) { (Message, Problem) = (text, true); return RedirectToPage(); }
    }

    public async Task<IActionResult> OnPostDeleteAsync(string? code, CancellationToken ct)
    {
        var name = store.Find(code)?.Name;
        if (code is null || !await store.RemoveAsync(db, code, ct)) return NotFound();
        await audit.WriteAsync("settings.language", null, $"Sprachdatei gelöscht: {name} ({code})", ct);
        Message = "Gelöscht.";
        return RedirectToPage();
    }

    private string NameOf(string code) => code == LanguageStore.Browser ? "Wie im Browser" : store.Find(code)?.Name ?? code;
    private static string DatesOf(string key) => DateStyle.All.FirstOrDefault(d => d.Key == key)?.Example ?? "Passend zur Sprache";
}
