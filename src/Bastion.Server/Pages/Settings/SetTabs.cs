namespace Bastion.Server.Pages.Settings;

/// <summary>Reiter einer Einstellungsseite (ab 0.97.2). Alle stehen auf der Seite, set-page.js blendet um. Der Server zeigt gleich den aus der Adresse, damit nichts springt.</summary>
public sealed class SetTabs(HttpContext context, params string[] all)
{
    /// <summary>Kürzel des offenen Reiters. Ohne oder mit unbekanntem „?tab=“ der erste.</summary>
    public string Open { get; } = all.FirstOrDefault(t => t.Equals(context.Request.Query["tab"], StringComparison.OrdinalIgnoreCase)) ?? all[0];
    /// <summary>Ein anderer Reiter, wenn die Seite dort etwas zu zeigen hat.</summary>
    public SetTabs When(bool yes, string tab) => yes ? new(tab, context, all) : this;
    private SetTabs(string open, HttpContext context, string[] all) : this(context, all) => Open = open;
    public string? Active(string tab) => Open == tab ? "active" : null;
    /// <summary>Für „hidden“: zu, wenn keiner der Reiter offen ist.</summary>
    public bool Closed(params string[] tabs) => !tabs.Contains(Open);
}
