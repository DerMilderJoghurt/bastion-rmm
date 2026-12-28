using Bastion.Extensions;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Settings;

/// <summary>Erweiterungen hochladen oder von GitHub holen, ein- und ausschalten und entfernen (ab 0.68.5).</summary>
[RequirePermission(Permissions.AgentsReleaseExtensionsView, global: true, Change = Permissions.AgentsReleaseExtensions)]
[HandlerPermission(Permissions.AgentsReleaseExtensionsCheck, "Search", "SearchAll")]
public sealed class ExtensionsModel(BastionDbContext db, ExtensionCatalog extensions, ExtensionSource sources, AgentConnectionTracker tracker, AuditLog audit) : PageModel
{
    public sealed record DeviceRow(Guid Id, string Name, string? Customer, string Extension, string? Tool, string Style, string State, string? Hint);

    public IReadOnlyList<InstalledExtension> All => extensions.All;
    public IReadOnlyList<ExtensionSourceSettings> Sources => sources.All;
    public FoundExtension? Offer(ExtensionSourceSettings from) => sources.Offer(from);
    public string? Newer(string extension) => sources.Newer(extension);
    public IReadOnlyDictionary<string, List<DeviceRow>> Devices { get; private set; } = new Dictionary<string, List<DeviceRow>>();
    [TempData] public string? Message { get; set; }
    [TempData] public bool MessageBad { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        var managers = All.Where(e => e.Active && e.Package!.Manifest.Kind == ExtensionPackage.PackageSourceKind).ToList();
        if (managers.Count == 0) return;
        var agents = await db.Agents.AsNoTracking().Where(a => a.OsPlatform == "windows" && a.RemovalRequestedUtc == null).OrderBy(a => a.Hostname)
            .Select(a => new { a.Id, a.Hostname, Customer = a.Site == null ? null : a.Site.Customer!.Name, a.AgentVersion, a.HealthJson }).ToListAsync(ct);
        Devices = managers.ToDictionary(e => e.State.Id, e => agents.Select(a =>
        {
            var health = HealthStore.Parse(a.HealthJson);
            var outdated = e.Package!.Manifest.SelfPackage is { } self ? health?.AppUpdateList?.FirstOrDefault(x => x.Source == e.State.Id && x.Id.Equals(self, StringComparison.OrdinalIgnoreCase)) : null;
            return Row(a.Id, a.Hostname, a.Customer, a.AgentVersion, tracker.IsConnected(a.Id), e, health?.Extensions?.FirstOrDefault(s => s.Id == e.State.Id), outdated?.Available);
        }).ToList());
    }

    internal static DeviceRow Row(Guid id, string name, string? customer, string? agent, bool online, InstalledExtension extension, ExtensionStatusDto? status, string? newer)
    {
        var minimum = extension.Package!.Manifest.MinAgent;
        if (!AgentFeatures.Supports(agent, minimum)) return new DeviceRow(id, name, customer, $"Braucht Agent {minimum}", null, "warn", "Agent zu alt", $"Installiert ist {agent}.");
        var version = status?.Version is { } v && status.Error is null ? v + (v == extension.State.Version ? "" : $", {extension.State.Version} folgt") : online ? "Wird übertragen" : "Folgt beim nächsten Verbinden";
        if (status?.Error is { } error) return new DeviceRow(id, name, customer, "Nicht geladen", status.ToolVersion, "bad", "Fehler", error);
        var updated = status is { SelfUpdatedUtc: { } at, SelfUpdatedFrom: { } from } ? $"{at.ToLocalTime():dd.MM.yyyy HH:mm} automatisch von {from} aktualisiert" : null;
        var (style, state) = !online ? ("outline", "Offline") : status is null ? ("outline", "Noch kein Stand") : status.ToolVersion is null ? ("outline", "Nicht installiert") : newer is not null ? ("warn", $"{newer} steht an") : ("ok", "Aktuell");
        return new DeviceRow(id, name, customer, version, status?.ToolVersion, style, state, updated);
    }

    private async Task<byte[]> BodyAsync(CancellationToken ct)
    {
        const int limit = ExtensionPackage.MaxBytes + 1;
        if (HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature) feature.MaxRequestBodySize = limit;
        if (Request.ContentLength > limit) throw new ExtensionException("Die Datei ist zu groß für eine Erweiterung.");
        using var buffer = new MemoryStream();
        await Request.Body.CopyToAsync(buffer, ct);
        return buffer.ToArray();
    }

    /// <summary>Prüft die gewählte Datei, ohne sie zu speichern.</summary>
    public async Task<IActionResult> OnPostCheckFileAsync(CancellationToken ct)
    {
        try
        {
            var m = extensions.Check(await BodyAsync(ct)).Manifest;
            var old = All.FirstOrDefault(e => e.State.Id == m.Id)?.State;
            return new JsonResult(new { ok = true, m.Name, m.Version, m.Description, server = AppInfo.Version.Split('+')[0], old = old?.Version });
        }
        catch (ExtensionException ex) { return new JsonResult(new { ok = false, message = ex.Message }); }
    }

    public async Task<IActionResult> OnPostUploadAsync(CancellationToken ct)
    {
        try
        {
            Done(await AddAsync(null, async () => await extensions.AddAsync(db, await BodyAsync(ct), CurrentUser, null, ct), ct));
            return new JsonResult(new { ok = true });
        }
        catch (ExtensionException ex) { return new JsonResult(new { ok = false, message = ex.Message }); }
    }

    public async Task<IActionResult> OnPostInstallAsync(string? source, CancellationToken ct)
    {
        try { return Done(await AddAsync(sources.Find(source)?.Repository, () => sources.InstallAsync(db, source, CurrentUser, ct), ct)); }
        catch (ExtensionException ex) { return Back(ex.Message, bad: true); }
    }

    private async Task<string> AddAsync(string? repository, Func<Task<InstalledExtension>> add, CancellationToken ct)
    {
        var before = All.ToDictionary(e => e.State.Id, e => e.State);
        var added = await add();
        var old = before.GetValueOrDefault(added.State.Id);
        var label = $"{added.State.Name} {added.State.Version}";
        await audit.WriteAsync(old is null ? "extension.add" : "extension.update", label, (repository is null ? "hochgeladen" : $"von GitHub, {repository}") + (old is null ? "" : $", vorher {old.Version}"), ct);
        return old is null ? $"{label} hinzugefügt. Die Erweiterung ist noch ausgeschaltet."
            : added.State.Enabled ? $"{label} eingespielt und weiter eingeschaltet. Die Geräte holen sich die neue Fassung jetzt." : $"{label} eingespielt. Die Erweiterung ist ausgeschaltet.";
    }

    public async Task<IActionResult> OnPostSwitchAsync(string? extension, bool on, bool confirmed, CancellationToken ct)
    {
        try
        {
            var before = All.FirstOrDefault(e => e.State.Id == extension)?.State.Enabled == true;
            if (await extensions.SwitchAsync(db, extension ?? "", on, confirmed, CurrentUser, ct) is not { } changed) return Back("Diese Erweiterung gibt es nicht mehr.", bad: true);
            if (on && before)
            {
                await audit.WriteAsync("extension.on", $"{changed.State.Name} {changed.State.Version}", "Geänderte Bedingungen bestätigt", ct);
                return Back("Gemerkt.");
            }
            await audit.WriteAsync(on ? "extension.on" : "extension.off", $"{changed.State.Name} {changed.State.Version}", on && changed.State.ConfirmedUtc is not null ? "Bedingungen bestätigt" : "", ct);
            return Back(on ? $"{changed.State.Name} ist eingeschaltet. Verbundene Geräte holen sich die Erweiterung jetzt, alle anderen beim nächsten Verbinden." : $"{changed.State.Name} ist ausgeschaltet. Was auf den Geräten installiert ist, bleibt dort.");
        }
        catch (ExtensionException ex) { return Back(ex.Message, bad: true); }
    }

    public async Task<IActionResult> OnPostRemoveAsync(string? extension, CancellationToken ct)
    {
        if (await extensions.RemoveAsync(db, extension ?? "", ct) is not { } removed) return Back("Diese Erweiterung gibt es nicht mehr.", bad: true);
        await audit.WriteAsync("extension.remove", $"{removed.Name} {removed.Version}", "", ct);
        return Back($"{removed.Name} ist entfernt. Was auf den Geräten installiert ist, bleibt dort.");
    }

    /// <param name="source">Kennung des Repositorys, das geändert wird; leer = ein weiteres hinzufügen.</param>
    public async Task<IActionResult> OnPostSourceAsync(string? source, string? repository, string? token, bool removeToken, int interval, CancellationToken ct)
    {
        if (AgentSource.NormalizeRepository(repository) is not { } repo) return Back("Nicht gespeichert: Bitte die Adresse des Repositorys auf GitHub angeben, zum Beispiel https://github.com/name/repository.", bad: true);
        token = token?.Trim() ?? "";
        if (token.Length > 0 && !ExtensionSource.IsToken(token)) return Back("Nicht gespeichert: Das ist kein Token von GitHub.", bad: true);
        if (!AgentSourceSettings.IsInterval(interval)) return Back("Nicht gespeichert: Bitte einen Abstand zwischen 1 Stunde und 30 Tagen wählen.", bad: true);
        var old = string.IsNullOrEmpty(source) ? null : sources.Find(source)?.Repository;
        ExtensionSourceSettings saved;
        try { saved = await sources.SaveAsync(db, string.IsNullOrEmpty(source) ? null : source, repo, token, removeToken, interval, ct); }
        catch (ExtensionException ex) { return Back($"Nicht gespeichert: {ex.Message}", bad: true); }
        var change = old is null ? "hinzugefügt, " : old.Equals(repo, StringComparison.OrdinalIgnoreCase) ? "" : $"vorher {old}, ";
        await audit.WriteAsync("extension.source", repo, change + (token.Length > 0 ? "neuer Token hinterlegt" : saved.HasToken ? "mit Token" : "ohne Token"), ct);
        return await SearchAsync(saved.Id, "Gespeichert. ", ct);
    }

    public async Task<IActionResult> OnPostRemoveSourceAsync(string? source, CancellationToken ct)
    {
        if (await sources.RemoveAsync(db, source, ct) is not { } removed) return Back("Dieses Repository ist nicht mehr hinterlegt.", bad: true);
        await audit.WriteAsync("extension.source", removed.Repository, "Adresse und Token entfernt", ct);
        return Back($"{removed.Repository} ist entfernt. Vorhandene Erweiterungen bleiben.");
    }

    public Task<IActionResult> OnPostSearchAsync(string? source, CancellationToken ct) => SearchAsync(source, "", ct);

    private async Task<IActionResult> SearchAsync(string? id, string prefix, CancellationToken ct)
    {
        try
        {
            await sources.CheckAsync(db, id, ct);
            return Back(prefix + (sources.Find(id) is { } settings && Offer(settings) is { } offer ? $"{offer.Name} {offer.Version} ist verfügbar." : "Es gibt keine neuere Fassung."));
        }
        catch (ExtensionException ex) { return Back(prefix + ex.Message, bad: true); }
    }

    /// <summary>Sucht in allen Repositorys. Ein Fehler in einem hält die anderen nicht auf, er steht danach in der Liste.</summary>
    public async Task<IActionResult> OnPostSearchAllAsync(CancellationToken ct)
    {
        var failed = 0;
        foreach (var s in Sources)
        {
            try { await sources.CheckAsync(db, s.Id, ct); }
            catch (ExtensionException) { failed++; }
        }
        var offers = Sources.Select(Offer).OfType<FoundExtension>().Select(o => $"{o.Name} {o.Version}").Distinct().ToList();
        return Back((offers.Count == 0 ? "Es gibt keine neuere Fassung." : $"Verfügbar: {string.Join(", ", offers)}.")
            + (failed == 0 ? "" : failed == 1 ? " Ein Repository war nicht abrufbar, der Grund steht in der Liste." : $" {failed} Repositorys waren nicht abrufbar, die Gründe stehen in der Liste."), bad: failed > 0);
    }

    private string CurrentUser => User.Identity?.Name ?? "unbekannt";
    private RedirectToPageResult Done(string message) => Back(message);

    private RedirectToPageResult Back(string message, bool bad = false)
    {
        (Message, MessageBad) = (message, bad);
        return RedirectToPage();
    }
}
