using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Server.OwnPackages;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Blocks;

/// <summary>Gerät, das Dateien gerade an seinen Standort weitergibt.</summary>
public sealed record BlockNeighbour(Guid Agent, Guid Site, string Address, DateTimeOffset Until);

/// <summary>Wer im Standort gerade welche Dateien weitergibt. Nur im Arbeitsspeicher, ohne einen Nachbarn lädt jeder vom Server.</summary>
public sealed class BlockNeighbours(TimeProvider time)
{
    private readonly ConcurrentDictionary<Guid, BlockNeighbour> _all = new();
    public void Offer(BlockNeighbour n) => _all[n.Agent] = n;
    /// <summary>Bietet das Gerät im Ergebnis seine Dateien an, holen die nächsten sie dort.</summary>
    public void Take(Guid agent, Guid site, JsonElement? data)
    {
        if (data is not { ValueKind: JsonValueKind.Object } o || !o.TryGetProperty("anbieten", out var at) || at.GetString() is not { } address || !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6) || address.Length > 200 || address.Any(char.IsWhiteSpace)) return;
        Offer(new(agent, site, address, time.GetUtcNow().AddMinutes(55)));
    }
    public IReadOnlyList<string> At(Guid? site, Guid self) => site is null ? [] : [.. _all.Values.Where(n => n.Site == site && n.Agent != self && n.Until > time.GetUtcNow()).Take(3).Select(n => n.Address)];
}

/// <summary>Was ein Baustein nur vom Server erfährt: Namen für Platzhalter, bekannte Schlüssel, Links zu Dateien.</summary>
public sealed class BlockService(BastionDbContext db, BlockNeighbours neighbours, IDataProtectionProvider protection)
{
    /// <summary>So lange gilt ein Link. Er führt zu genau einer Datei.</summary>
    private static readonly TimeSpan LinkLife = TimeSpan.FromHours(6);
    private readonly ITimeLimitedDataProtector _links = protection.CreateProtector("Bastion.BlockFiles.v1").ToTimeLimitedDataProtector();
    private (Guid Agent, string Customer, string Site)? _place;

    /// <summary>Setzt {Kunde}, {Standort} und {Gerät} ein, mit {Kunde:3} nur die ersten drei Zeichen. Was sonst in Klammern steht, bleibt.</summary>
    public async Task<string> PlaceAsync(AgentEntity agent, string text, CancellationToken ct)
    {
        if (_place?.Agent != agent.Id)
        {
            var at = await db.Agents.AsNoTracking().Where(a => a.Id == agent.Id).Select(a => new { Site = a.Site!.Name, Customer = a.Site.Customer!.Name }).FirstOrDefaultAsync(ct);
            _place = (agent.Id, at?.Customer ?? "", at?.Site ?? "");
        }
        return Fill(text, _place.Value.Customer, _place.Value.Site, agent.Hostname);
    }

    internal static string Fill(string text, string customer, string site, string device) => System.Text.RegularExpressions.Regex.Replace(text, @"\{(Kunde|Standort|Gerät)(?::(\d{1,2}))?\}", m =>
    {
        var value = m.Groups[1].Value switch { "Kunde" => customer, "Standort" => site, _ => device };
        return m.Groups[2].Success && int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) is var n && value.Length > n ? value[..n] : value;
    }, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

    /// <param name="mode">Was jemand im Job gewählt hat.</param>
    /// <param name="given">Was die Vorgabe festlegt.</param>
    public async Task<Dictionary<string, string>> SystemAsync(DeviceBlock block, AgentEntity agent, string? mode, IReadOnlyDictionary<string, string>? given, IReadOnlyDictionary<string, string> values, CancellationToken ct)
    {
        // Jobs und Workflows teilen sich eine Ablage je Baustein, jede Vorgabe hat ihre eigene.
        Dictionary<string, string> result = new() { ["modus"] = mode ?? BlockModes.Apply, ["baustein"] = block.Key };
        foreach (var (key, value) in given ?? new Dictionary<string, string>()) result[key] = value;
        if (block.Key == "bitlocker")
            result["bekannt"] = string.Join('\n', await db.BitLockerKeys.AsNoTracking().Where(k => k.AgentId == agent.Id && k.Current && k.Secret != null && k.KeyId != "").Select(k => k.KeyId).ToListAsync(ct));
        if (block.Key == "files" && result["modus"] != BlockModes.Revert)
        {
            var files = BlockFiles.Read(values.GetValueOrDefault("dateien"));
            result["quellen"] = string.Join('\n', files.Select(f => $"{f.Sha256};{f.Size};{BlockFiles.Path}{_links.Protect($"{agent.Id:N}{f.Sha256}", LinkLife)};{f.Name}"));
            if (values.GetValueOrDefault("weiterreichen") == "true") result["nachbarn"] = string.Join('\n', neighbours.At(agent.SiteId, agent.Id));
        }
        foreach (var empty in result.Where(r => r.Value.Length == 0).Select(r => r.Key).ToList()) result.Remove(empty);
        return result;
    }

    /// <summary>Prüft einen Link aus dem Skript.</summary>
    public string? FileOf(string token, out Guid agent)
    {
        agent = default;
        try { return _links.Unprotect(token) is { Length: 96 } inside && Guid.TryParseExact(inside[..32], "N", out agent) ? inside[32..] : null; }
        catch (CryptographicException) { return null; }
    }
}

/// <summary>Eine Datei, so wie sie im Baustein „Dateien verteilen“ steht.</summary>
public sealed record BlockFile(string Sha256, long Size, string Name);

/// <summary>Dateien zum Verteilen: annehmen, ausliefern und wegräumen.</summary>
public static class BlockFiles
{
    public const string Path = "/api/agent/files/";
    public const int Max = 50;

    /// <summary>Je Zeile „Prüfsumme;Größe;Name“.</summary>
    public static IReadOnlyList<BlockFile> Read(string? text) => [.. (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(';', 3)).Where(p => p.Length == 3 && p[0].Length == 64 && p[0].All(char.IsAsciiHexDigit) && long.TryParse(p[1], out _) && p[2].Length > 0)
        .Select(p => new BlockFile(p[0].ToLowerInvariant(), long.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture), p[2]))];

    public static string? Problem(string? text)
    {
        var lines = BlockCatalog.Lines(text);
        var files = Read(text);
        if (files.Count == 0 || files.Count != lines.Count) return "Bitte mindestens eine Datei hochladen.";
        if (files.Count > Max) return $"Es gehen höchstens {Max} Dateien auf einmal. Pack sie in eine ZIP-Datei und lass sie am Gerät entpacken.";
        return files.FirstOrDefault(f => OwnPackageRules.FileName(f.Name) != f.Name) is { } wrong ? $"Der Dateiname „{wrong.Name}“ geht unter Windows nicht." : files.DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase).Count() < files.Count ? "Zwei Dateien heißen gleich." : null;
    }

    /// <summary>Der Link steht nur im Auftrag für genau dieses Gerät und verfällt.</summary>
    public static async Task<IResult> DownloadAsync(string token, HttpContext http, BlockService blocks, BastionDbContext db, OwnFiles files, OwnDownloads downloads, ILogger<BlockService> logger, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (blocks.FileOf(token, out var agent) is not { } sha || await db.BlockFiles.AsNoTracking().Where(f => f.Sha256 == sha).Select(f => f.Name).FirstOrDefaultAsync(ct) is not { } name) return Results.NotFound();
        return await downloads.SendAsync(http, db, files, agent, sha, () => logger.LogInformation("Dateien: {Agent} lädt „{File}“{From}", agent, name, http.Request.Headers.Range.Count > 0 ? $", Fortsetzung {http.Request.Headers.Range}" : ""), ct);
    }

    /// <summary>Wirft Einträge weg, die seit einem Tag niemand mehr nennt. Den Inhalt räumt danach der Paketspeicher auf.</summary>
    public static async Task CleanAsync(BastionDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var before = now.AddDays(-1);
        var old = await db.BlockFiles.Where(f => f.CreatedUtc < before).ToListAsync(ct);
        if (old.Count == 0) return;
        List<string> texts = [.. await db.Jobs.AsNoTracking().Where(j => j.Kind == Jobs.JobKinds.Block).Select(j => j.OptionsJson).ToListAsync(ct), .. await db.Baselines.AsNoTracking().Where(b => b.Block == "files").Select(b => b.ValuesJson).ToListAsync(ct),
            .. await db.Workflows.AsNoTracking().Select(w => w.DefinitionJson).ToListAsync(ct), .. await db.WorkflowVersions.AsNoTracking().Select(w => w.DefinitionJson).ToListAsync(ct)];
        texts.RemoveAll(t => !t.Contains("dateien", StringComparison.Ordinal));
        db.BlockFiles.RemoveRange(old.Where(f => !texts.Exists(t => t.Contains(f.Sha256, StringComparison.OrdinalIgnoreCase))));
        await db.SaveChangesAsync(ct);
    }
}
