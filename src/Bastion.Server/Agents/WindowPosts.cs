using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>Hinweis oder Link im Agent-Fenster (ab 0.113.0).</summary>
/// <param name="Kind">note oder link.</param>
/// <param name="CustomerId">null = für alle.</param>
/// <param name="Title">Überschrift des Hinweises oder Beschriftung des Links.</param>
/// <param name="Text">Text des Hinweises oder Adresse des Links.</param>
/// <param name="Level">Nur bei Hinweisen: info oder warn.</param>
/// <param name="From">Erst ab dann zu sehen.</param>
/// <param name="Until">Danach nicht mehr zu sehen, null = bis ihn jemand löscht.</param>
public sealed record WindowPost(Guid Id, string Kind, Guid? CustomerId, string Title, string Text, string Level, DateTimeOffset From, DateTimeOffset? Until, string By, DateTimeOffset At)
{
    public const string Note = "note", Link = "link";
    public bool Visible(DateTimeOffset now) => From <= now && (Until is null || Until > now);
}

/// <summary>Hinweise und Links, die Benutzer im Agent-Fenster sehen, für alle oder einen Kunden.</summary>
public sealed class WindowPosts
{
    private const string Key = "agent.window.posts";
    public const int MaxTitle = 100, MaxText = 1000, MaxUrl = 1000, MaxPosts = 500;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private volatile IReadOnlyList<WindowPost> _all = [];
    public IReadOnlyList<WindowPost> All => _all;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
        => _all = Parse(await db.Settings.AsNoTracking().Where(s => s.Key == Key).Select(s => s.Value).FirstOrDefaultAsync(ct));

    private static IReadOnlyList<WindowPost> Parse(string? json)
    {
        try { return string.IsNullOrEmpty(json) ? [] : JsonSerializer.Deserialize<List<WindowPost>>(json, JsonSerializerOptions.Web) ?? []; }
        catch (JsonException) { return []; }
    }

    public IEnumerable<WindowPost> For(string kind, Guid? customer, DateTimeOffset now) => _all.Where(p => p.Kind == kind && (p.CustomerId is null || p.CustomerId == customer) && p.Visible(now));

    public async Task ChangeAsync(BastionDbContext db, Func<List<WindowPost>, List<WindowPost>> change, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
            var list = change([.. Parse(row?.Value)]);
            if (row is null) db.Settings.Add(row = new() { Key = Key });
            row.Value = JsonSerializer.Serialize(list, JsonSerializerOptions.Web);
            await db.SaveChangesAsync(ct);
            _all = list;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Adresse eines Links: Webseite, E-Mail oder Telefon. Was sonst noch ein Programm starten könnte, ist nicht erlaubt.</summary>
    /// <returns>null = so nicht erlaubt.</returns>
    public static string? CleanUrl(string? url)
    {
        var text = CleanText.Of(url ?? "")?.Trim() ?? "";
        if (text.Length is 0 or > MaxUrl || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return null;
        // „hilfe.example.de“ und „support@example.de“ versteht jeder.
        if (!text.Contains(':')) text = text.Contains('@') ? "mailto:" + text : "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme switch
        {
            "http" or "https" when uri.Host.Length > 0 && uri.UserInfo.Length == 0 => uri.AbsoluteUri,
            "mailto" when text.Contains('@') => uri.AbsoluteUri,
            "tel" when text[4..].Any(char.IsAsciiDigit) && text[4..].All(c => char.IsAsciiDigit(c) || c is '+' or '-' or '/' or '(' or ')' or '.') => text,
            _ => null,
        };
    }
}
