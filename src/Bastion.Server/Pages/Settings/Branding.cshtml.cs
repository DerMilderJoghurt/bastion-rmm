using Bastion.Server.Agents;
using Bastion.Server.Branding;
using Bastion.Server.Chat;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Name, Farbe und Logo der eigenen Firma (ab 0.70.3).</summary>
[RequirePermission(Permissions.SettingsBrandingView, global: true, Change = Permissions.SettingsBranding)]
public sealed class BrandingModel(BastionDbContext db, BrandSettings brand, InterfaceSettings interfaces, ChatService chats, AuditLog audit) : PageModel
{
    public const string Web = "web", Agent = "agent", Login = "login";
    /// <summary>Ein Bild mit „Ersetzen“ und Zurücksetzen.</summary>
    /// <param name="Fallback">Was ohne eigenes Bild zu sehen ist.</param>
    public sealed record Slot(string Kind, string Label, string Fallback, string Accept, bool Light);

    [BindProperty(SupportsGet = true)] public string Tab { get; set; } = Web;
    [TempData] public string? Message { get; set; }
    [TempData] public string? Error { get; set; }

    public void OnGet() { if (Tab is not (Agent or Login)) Tab = Web; }

    /// <summary>Farben für die Vorschau, damit sie genau so gerechnet sind wie auf der fertigen Seite.</summary>
    public IActionResult OnGetColors(string? color, string? backDark, string? backLight)
    {
        var clean = new BrandTexts(Color: color ?? "", BackDark: backDark ?? "", BackLight: backLight ?? "").Clean();
        return new JsonResult(new { dark = BrandColors.Css(true, clean.Color, clean.BackDark), light = BrandColors.Css(false, clean.Color, clean.BackLight) });
    }

    public Task<IActionResult> OnPostWebAsync(string? name, string? subtitle, string? color, string? backDark, string? backLight, string? company, string? address, string? email, string? phone, string? website, string[]? drop, CancellationToken ct)
    {
        static bool Wrong(string? value) => !string.IsNullOrWhiteSpace(value) && Bastion.Server.Customers.CompanyData.CleanColor(value).Length == 0;
        if (Wrong(color) || Wrong(backDark) || Wrong(backLight))
        {
            Error = Wrong(color) ? "Die Akzentfarbe muss so aussehen: #4C7DFF." : "Die Hintergrundfarbe muss so aussehen: #101820.";
            return Task.FromResult<IActionResult>(RedirectToPage());
        }
        if (BrandTexts.ContactError(email, website) is { } wrong)
        {
            Error = wrong;
            return Task.FromResult<IActionResult>(RedirectToPage());
        }
        return SaveAsync(brand.Texts with { Company = company ?? "", Address = address ?? "", Email = email ?? "", Phone = phone ?? "", Website = website ?? "", Name = name ?? "", Subtitle = subtitle ?? "", Color = color ?? "", BackDark = backDark ?? "", BackLight = backLight ?? "" }, [BrandImages.LogoDark, BrandImages.LogoLight], drop, ct);
    }

    public Task<IActionResult> OnPostAgentAsync(string? agentTitle, string? agentSubtitle, string[]? drop, CancellationToken ct)
        => SaveAsync(brand.Texts with { AgentTitle = agentTitle ?? "", AgentSubtitle = agentSubtitle ?? "" }, [BrandImages.TrayDark, BrandImages.TrayLight], drop, ct);

    public Task<IActionResult> OnPostLoginAsync(int opacity, string[]? drop, CancellationToken ct)
        => SaveAsync(brand.Texts with { Opacity = opacity }, [BrandImages.Login], drop, ct);

    public Task<IActionResult> OnPostResetAsync(CancellationToken ct) => SaveAsync(new(), BrandImages.All, [.. BrandImages.All], ct);

    /// <param name="kinds">Bilder dieses Reiters.</param>
    private async Task<IActionResult> SaveAsync(BrandTexts texts, IReadOnlyList<string> kinds, string[]? drop, CancellationToken ct)
    {
        Dictionary<string, (string, byte[])?> images = [];
        foreach (var kind in kinds)
        {
            if (Request.HasFormContentType && Request.Form.Files[kind] is { Length: > 0 } file)
            {
                if (file.Length > BrandImages.MaxLogin) return Failed($"{BrandImages.Label(kind)}: Das Bild ist zu groß.");
                using var buffer = new MemoryStream((int)file.Length);
                await file.CopyToAsync(buffer, ct);
                var data = buffer.ToArray();
                if (BrandImages.Check(kind, data) is var (type, error) && type is null) return Failed(error!);
                images[kind] = (type, data);
            }
            else if (drop?.Contains(kind) == true && brand.Image(kind) is not null) images[kind] = null;
        }
        var (before, after) = (brand.Texts, texts.Clean());
        if (before == after && images.Count == 0)
        {
            Message = "Es hat sich nichts geändert.";
            return RedirectToPage(new { tab = Tab });
        }
        await brand.SaveAsync(db, after, images, ct);
        audit.Compare("Name", before.Name, after.Name).Compare("Untertitel", before.Subtitle, after.Subtitle).Compare("Akzentfarbe", before.Color, after.Color)
            .Compare("Hintergrund im dunklen Design", before.BackDark, after.BackDark).Compare("Hintergrund im hellen Design", before.BackLight, after.BackLight)
            .Compare("Fenstertitel des Agents", before.AgentTitle, after.AgentTitle).Compare("Untertitel des Agents", before.AgentSubtitle, after.AgentSubtitle)
            .Compare("Firma", before.Company, after.Company).Compare("Anschrift", before.Address, after.Address).Compare("E-Mail", before.Email, after.Email).Compare("Telefon", before.Phone, after.Phone).Compare("Webseite", before.Website, after.Website)
            .Compare("Deckkraft des Anmeldefensters", $"{before.Opacity} %", $"{after.Opacity} %");
        foreach (var (kind, image) in images) audit.Compare(BrandImages.Label(kind), "", image is null ? "entfernt" : "ersetzt");
        await audit.WriteAsync("settings.branding", null, Tab switch { Agent => "Agent", Login => "Anmeldeseite", _ => kinds.Count == BrandImages.All.Count ? "Alles auf Standard" : "Weboberfläche" }, ct);
        // Farbe und Logo zeigt auch das Gerät, wenn der Kunde nichts Eigenes hat.
        if (OnDevice(before) != OnDevice(after) || images.Keys.Any(k => k != BrandImages.Login))
        {
            await interfaces.PushAsync(db, db.Agents, ct);
            await chats.PushAsync(db, db.Agents, ct);
        }
        Message = "Branding gespeichert.";
        return RedirectToPage(new { tab = Tab });
    }

    /// <summary>Nur was am Gerät zu sehen ist.</summary>
    private static BrandTexts OnDevice(BrandTexts texts) => texts with { Name = "", Subtitle = "", Opacity = 0, BackDark = "", BackLight = "", Company = "", Address = "", Email = "", Phone = "", Website = "" };

    private RedirectToPageResult Failed(string error)
    {
        Error = error;
        return RedirectToPage(new { tab = Tab });
    }
}
