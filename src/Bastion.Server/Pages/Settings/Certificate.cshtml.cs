using Bastion.Server.Data;
using Bastion.Server.Tls;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Zertifikat, das Bastion selbst zeigt (ab 0.113.0): hochladen, bei Let's Encrypt holen, umstellen und zurück.</summary>
[RequirePermission(Permissions.SettingsCertificateView, global: true, Change = Permissions.SettingsCertificate), RequestSizeLimit(4 * CertificateReader.MaxBytes)]
public sealed class CertificateModel(BastionDbContext db, ServerCertificates certificates, AuditLog audit, Demo.DemoMode demo, TimeProvider time) : PageModel
{
    /// <summary>Was davon auf der Seite und in der API steht. Der Schlüssel gehört nie dazu.</summary>
    /// <param name="Source">upload, acme, folder (liegt im Ordner des Containers) oder self (selbstsigniert).</param>
    /// <param name="Missing">Adressen von Bastion, für die es nicht gilt.</param>
    public sealed record View(string Source, string Subject, IReadOnlyList<string> Names, string Issuer, DateTimeOffset From, DateTimeOffset Until, int Days, string Thumbprint, bool Trusted, bool ChainMissing, IReadOnlyList<string> Missing);
    public sealed record Device(Guid Id, string Name, string Customer, string Agent, DateTimeOffset? Seen);

    /// <summary>false = Bastion läuft ohne eigenes HTTPS, ein Reverse Proxy davor kümmert sich darum.</summary>
    public bool Https => certificates.Enabled || demo.Enabled;
    public bool Demo => demo.Enabled;
    public View? Shown { get; private set; }
    public View? Waiting { get; private set; }
    /// <summary>Geräte, die nach dem Umstellen nicht mehr verbinden würden.</summary>
    public IReadOnlyList<Device> Lost { get; private set; } = [];
    public bool CanGoBack => certificates.Current.Turned;
    public string Standard => certificates.FromFile ? "folder" : "self";
    public string Way => certificates.Current.Plan?.Way ?? AcmeOrder.Http;
    public string Provider => certificates.Current.Plan?.Provider ?? "";
    public IReadOnlyList<string> AcmeNames => certificates.Current.Plan?.Names ?? [];
    public bool Planned => certificates.Current.Plan is not null;
    public string LastError => certificates.Current.Error;
    public DateTimeOffset? LastTry => certificates.Current.Tried;
    /// <summary>Ab wann Bastion von selbst verlängert.</summary>
    public DateTimeOffset? RenewsFrom => certificates.Current.Active is { Source: ServerCertificates.Acme } a ? a.Until - (a.Until - a.From) / 3 : null;
    [TempData] public string? Message { get; set; }
    [TempData] public string? Failed { get; set; }

    internal IReadOnlyDictionary<string, string> Fields => certificates.Open();
    internal string Suggested => string.Join(", ", new[] { ServerHost(0), ServerHost(1) }.OfType<string>().Where(h => h.Contains('.') && !System.Net.IPAddress.TryParse(h, out _)).Distinct());
    private string? ServerHost(int i) => Agents.ServerAddresses.Clean($"{Request.Scheme}://{Request.Host}").Url is var here && certificates.Hosts.ElementAtOrDefault(i) is { } host ? host : i == 0 && here is not null ? new Uri(here).IdnHost : null;

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (demo.Enabled)
        {
            var from = time.GetUtcNow().AddDays(-20);
            Shown = new(ServerCertificates.Acme, "rmm.beispiel.example", ["rmm.beispiel.example"], "Let's Encrypt", from, from.AddDays(90), 70, new string('A', 64), true, false, []);
            return;
        }
        if (!certificates.Enabled) return;
        Shown = Of(certificates.Shown);
        if (certificates.Current.Next is not { } next) return;
        Waiting = Of(next);
        Lost = [.. (await certificates.LostAsync(db, next, ct)).Select(d => new Device(d.Id, d.Name, d.Customer, d.Version, d.Seen))];
    }

    private View Of(ServerCertificates.Entry e) => new(e.Source.Length > 0 ? e.Source : Standard, e.Subject, e.Names, e.Issuer, e.From, e.Until, (int)Math.Floor((e.Until - time.GetUtcNow()).TotalDays), e.Thumbprint, !e.Pinned, e.Gap, certificates.Uncovered(e));

    public async Task<IActionResult> OnPostUploadAsync(IFormFile? file, IFormFile? key, string? password, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return Done("Wähle zuerst eine Datei aus.", "");
        if (file.Length > CertificateReader.MaxBytes || key?.Length > CertificateReader.MaxBytes) return Done("Diese Datei ist zu groß für ein Zertifikat.", "");
        return Done(demo.Enabled ? DemoText : await certificates.OfferAsync(db, await BytesAsync(file, ct), key is { Length: > 0 } ? await BytesAsync(key, ct) : null, password, ct), "Das Zertifikat ist geprüft und vorgemerkt. Sieh es dir an und stelle dann um.");
    }

    public async Task<IActionResult> OnPostStandardAsync(CancellationToken ct) => Done(demo.Enabled ? DemoText : await certificates.OfferStandardAsync(db, ct), "Vorgemerkt. Sieh es dir an und stelle dann um.");
    public async Task<IActionResult> OnPostDropAsync(CancellationToken ct) => Done(demo.Enabled ? DemoText : await certificates.DropAsync(db, ct), "Verworfen.");

    /// <param name="anyway">Auch dann, wenn Geräte die Verbindung verlieren oder das Zertifikat nicht zur Adresse passt.</param>
    public async Task<IActionResult> OnPostUseAsync(bool anyway, CancellationToken ct)
    {
        var error = demo.Enabled ? DemoText : await certificates.TakeAsync(db, anyway, ct);
        if (error is null) await RecordAsync();
        return Done(error, "Umgestellt. Neue Verbindungen benutzen ab sofort das neue Zertifikat.");
    }

    public async Task<IActionResult> OnPostBackAsync(CancellationToken ct)
    {
        var error = demo.Enabled ? DemoText : await certificates.BackAsync(db, ct);
        if (error is null) await RecordAsync();
        return Done(error, "Das vorherige Zertifikat gilt wieder.");
    }

    private Task RecordAsync()
        => audit.WriteAsync("settings.certificate", null, $"{certificates.Shown.Names.FirstOrDefault() ?? certificates.Shown.Subject}, gültig bis {certificates.Shown.Until.ToLocalTime():dd.MM.yyyy}", CancellationToken.None);

    /// <param name="Secrets">Zugangsdaten je Anbieter, Schlüssel „anbieter-feld“.</param>
    public sealed record PlanInput(string? Names, string? Way, string? Provider, Dictionary<string, string?>? Secrets);

    public async Task<IActionResult> OnPostAsync(PlanInput input, CancellationToken ct)
    {
        var fields = (input.Secrets ?? []).Where(f => f.Key.StartsWith(input.Provider + "-", StringComparison.Ordinal)).ToDictionary(f => f.Key[(input.Provider!.Length + 1)..], f => f.Value);
        var error = demo.Enabled ? DemoText : await certificates.PlanAsync(db, input.Names, input.Way ?? "", input.Provider, fields, ct);
        if (error is null) await audit.WriteAsync("settings.certificate", null, $"Let's Encrypt: {string.Join(", ", AcmeNames)}{(DnsProvider.Find(Provider) is { } p ? $" · {p.Name}" : "")}", ct);
        return Done(error, "Gespeichert.");
    }

    /// <param name="test">Probelauf gegen die Testumgebung von Let's Encrypt.</param>
    public IActionResult OnPostObtain(bool test) => Done(demo.Enabled ? DemoText : certificates.Start(test), "");

    /// <summary>Wie weit Bastion gerade ist.</summary>
    public IActionResult OnGetProgress() => new JsonResult(certificates.Run is { } r ? new { running = r.Running, steps = r.Steps.Select(Texts.Say), error = Texts.Say(r.Error), test = r.Test, at = r.At } : null);

    internal ServerCertificates.Progress? Run => certificates.Run;

    private const string DemoText = "In der Demo lässt sich das nicht ändern.";

    private static async Task<byte[]> BytesAsync(IFormFile file, CancellationToken ct)
    {
        using var memory = new MemoryStream();
        await file.CopyToAsync(memory, ct);
        return memory.ToArray();
    }

    private IActionResult Done(string? error, string good)
    {
        if (error is not null) Failed = error; else if (good.Length > 0) Message = good;
        return RedirectToPage();
    }
}
