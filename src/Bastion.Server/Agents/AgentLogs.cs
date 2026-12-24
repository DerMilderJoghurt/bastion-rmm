using System.Globalization;
using System.IO.Compression;
using System.Text;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Agents;

/// <summary>
/// Die Logs der Agents auf dem Server (ab 0.74.0), damit sie sich auch bei ausgeschaltetem Gerät lesen lassen. Der Agent schickt neue Zeilen alle paar Minuten.
/// Gespeichert sind sie gepackt in Stücken von höchstens <see cref="MaxPart"/>, ältere als die Aufbewahrung löscht <see cref="LogRetention"/>.
/// </summary>
public sealed class AgentLogs(TimeProvider time)
{
    private const string OnKey = "agentlog.on", SizeKey = "agentlog.mb";
    public const int DefaultMegaBytes = 10, MaxMegaBytes = 1000;
    public static readonly IReadOnlyList<int> Choices = [2, 5, 10, 25, 50, 100];
    /// <summary>Bis zu dieser Größe wird ein Stück ergänzt. Ein größeres müsste jedes Mal ganz neu geschrieben werden.</summary>
    internal const int MaxPart = 64 * 1024;

    private volatile bool _on = true;
    private volatile int _megaBytes = DefaultMegaBytes;
    public bool On => _on;
    /// <summary>So viel darf ein Gerät belegen, gepackt. Darüber verschwinden seine ältesten Zeilen.</summary>
    public int MegaBytes => _megaBytes;

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        var saved = await db.Settings.AsNoTracking().Where(s => s.Key == OnKey || s.Key == SizeKey).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        Set(saved.GetValueOrDefault(OnKey) != "0", int.TryParse(saved.GetValueOrDefault(SizeKey), NumberStyles.None, CultureInfo.InvariantCulture, out var mb) ? mb : DefaultMegaBytes);
    }

    public async Task SaveAsync(BastionDbContext db, bool on, int megaBytes, CancellationToken ct)
    {
        foreach (var (key, value) in new[] { (OnKey, on ? "1" : "0"), (SizeKey, megaBytes.ToString(CultureInfo.InvariantCulture)) })
        {
            var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == key, ct);
            if (row is null) db.Settings.Add(row = new SettingEntity { Key = key });
            row.Value = value;
        }
        await db.SaveChangesAsync(ct);
        Set(on, megaBytes);
    }

    internal void Set(bool on, int megaBytes) => (_on, _megaBytes) = (on, megaBytes is >= 1 and <= MaxMegaBytes ? megaBytes : DefaultMegaBytes);

    // ---- Annehmen ----
    public async Task<AgentLogReply> StoreAsync(BastionDbContext db, Guid agentId, AgentLogPart? part, CancellationToken ct)
    {
        var position = await db.Agents.AsNoTracking().Where(a => a.Id == agentId).Select(a => a.LogPosition).FirstOrDefaultAsync(ct);
        if (!On || part is null || part.From != position || AgentLogPart.DayOf(part.To) is not { } day || Read(part.Data) is not { Length: > 0 } text) return new(On, position);

        await using var step = await db.Database.BeginTransactionAsync(ct);
        // Kommt dasselbe Stück über eine zweite Verbindung noch einmal, ist die Stelle schon weiter.
        if (await db.Agents.Where(a => a.Id == agentId && a.LogPosition == part.From).ExecuteUpdateAsync(s => s.SetProperty(a => a.LogPosition, part.To), ct) == 0) return new(On, part.From);
        var end = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var at = time.GetUtcNow() < end ? time.GetUtcNow() : end;
        var last = await db.AgentLogs.Where(l => l.AgentId == agentId).OrderByDescending(l => l.Id).FirstOrDefaultAsync(ct);
        if (last is not null && last.Day == day && last.Size + text.Length <= MaxPart) Fill(last, Unpack(last.Data) + text, at);
        else
        {
            db.AgentLogs.Add(last = Fill(new AgentLogEntity { AgentId = agentId, Day = day }, text, at));
            await LimitAsync(db, agentId, last.Bytes, ct);
        }
        await db.SaveChangesAsync(ct);
        db.Entry(last).State = EntityState.Detached;
        await step.CommitAsync(ct);
        return new(On, part.To);
    }

    internal static AgentLogEntity Fill(AgentLogEntity row, string text, DateTimeOffset at)
    {
        (row.Data, row.Size, row.Lines, row.AtUtc) = (Pack(text), text.Length, text.AsSpan().Count('\n'), at);
        row.Bytes = row.Data.Length;
        return row;
    }

    private async Task LimitAsync(BastionDbContext db, Guid agentId, int added, CancellationToken ct)
    {
        var parts = await db.AgentLogs.Where(l => l.AgentId == agentId).OrderByDescending(l => l.Id).Select(l => new { l.Id, l.Bytes }).ToListAsync(ct);
        var total = (long)added;
        foreach (var p in parts)
            if ((total += p.Bytes) > MegaBytes * 1024L * 1024) { await db.AgentLogs.Where(l => l.AgentId == agentId && l.Id <= p.Id).ExecuteDeleteAsync(ct); return; }
    }

    internal static byte[] Pack(string text)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal)) gzip.Write(Encoding.UTF8.GetBytes(text));
        return buffer.ToArray();
    }

    internal static string Unpack(byte[] data)
    {
        using var reader = new StreamReader(new GZipStream(new MemoryStream(data), CompressionMode.Decompress), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Text eines Stücks vom Gerät, null = kaputt oder zu groß. Unkenntlich gemacht wird auch hier: Dem Gerät allein vertraut der Server nicht.</summary>
    internal static string? Read(byte[] data)
    {
        try
        {
            using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
            var buffer = new byte[2 * AgentLogPart.MaxText];
            var length = gzip.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            if (length == buffer.Length) return null;
            var text = Encoding.UTF8.GetString(buffer, 0, length).Replace("\0", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);
            if (text.Length > 0 && !text.EndsWith('\n')) text += "\n";
            return string.Join('\n', text.Split('\n').Select(LogSecrets.Mask));
        }
        catch (InvalidDataException) { return null; }
    }

    // ---- Lesen ----
    /// <summary>Wann zuletzt etwas ankam, null = der Server hat von diesem Gerät nichts.</summary>
    public static Task<DateTimeOffset?> LastAsync(BastionDbContext db, Guid agentId, CancellationToken ct)
        => db.AgentLogs.AsNoTracking().Where(l => l.AgentId == agentId).OrderByDescending(l => l.Id).Select(l => (DateTimeOffset?)l.AtUtc).FirstOrDefaultAsync(ct);

    /// <summary>Von hinten nach vorn wie am Gerät, siehe Agent: LogFile.Page. Im Speicher steht immer nur ein Stück.</summary>
    /// <param name="day">Nur bis zu diesem Tag.</param>
    /// <param name="cursor">„Stück:Zeile“ aus dem vorigen Teil.</param>
    public static async Task<AgentLogPage> PageAsync(BastionDbContext db, Guid agentId, int count, string? level, string? search, DateOnly? day, string? cursor, int maxChars, CancellationToken ct)
    {
        var (from, before) = cursor?.Split(':') is [var part, var line] && long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? (p, n) : (long.MaxValue, int.MaxValue);
        var ids = await db.AgentLogs.AsNoTracking().Where(l => l.AgentId == agentId && l.Id <= from && (day == null || l.Day <= day)).OrderByDescending(l => l.Id).Select(l => l.Id).ToListAsync(ct);
        var (found, chars) = (new List<string>(), 0);
        string? next = null;
        foreach (var id in ids)
        {
            var data = await db.AgentLogs.AsNoTracking().Where(l => l.Id == id).Select(l => l.Data).FirstOrDefaultAsync(ct);
            if (data is null) continue;
            var lines = Matching(Unpack(data), level, search).Where(l => id != from || l.Number < before).ToList();
            for (var i = lines.Count - 1; i >= 0; i--)
            {
                if (found.Count >= count || found.Count > 0 && chars + lines[i].Text.Length + 1 > maxChars)
                {
                    found.Reverse();
                    return new AgentLogPage(found, next);
                }
                found.Add(lines[i].Text);
                chars += lines[i].Text.Length + 1;
                next = string.Create(CultureInfo.InvariantCulture, $"{id}:{lines[i].Number}");
            }
        }
        found.Reverse();
        return new AgentLogPage(found, null);
    }

    private static IEnumerable<(int Number, string Text)> Matching(string text, string? level, string? search)
    {
        var (number, wanted) = (0, true);
        foreach (var line in text.TrimEnd('\n').Split('\n'))
        {
            // Eine Zeile ohne Zeitangabe gehört zur Meldung davor.
            if (AgentLogLevels.LevelOf(line) is not null) wanted = AgentLogLevels.Includes(level, line) && (string.IsNullOrEmpty(search) || line.Contains(search, StringComparison.OrdinalIgnoreCase));
            if (wanted) yield return (number, line);
            number++;
        }
    }

    /// <summary>Alles, was der Server von diesem Gerät hat, als eine Textdatei.</summary>
    public static async Task WriteAsync(BastionDbContext db, Guid agentId, Stream target, CancellationToken ct)
    {
        foreach (var id in await db.AgentLogs.AsNoTracking().Where(l => l.AgentId == agentId).OrderBy(l => l.Id).Select(l => l.Id).ToListAsync(ct))
            if (await db.AgentLogs.AsNoTracking().Where(l => l.Id == id).Select(l => l.Data).FirstOrDefaultAsync(ct) is { } data)
                await target.WriteAsync(Encoding.UTF8.GetBytes(Unpack(data).Replace("\n", "\r\n", StringComparison.Ordinal)), ct);
    }
}
