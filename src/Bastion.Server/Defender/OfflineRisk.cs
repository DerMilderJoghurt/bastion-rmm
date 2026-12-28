using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Defender;

/// <summary>
/// Vor der Prüfung beim Neustart (ab 0.106.0): Ist das Systemlaufwerk mit BitLocker geschützt, kann das Gerät danach bei der Abfrage des Wiederherstellungsschlüssels stehen bleiben, denn Windows startet dafür in eine andere Umgebung. Das soll jeder vorher wissen,
/// in der Oberfläche, über die API und über MCP. Von selbst hält Bastion BitLocker nicht an, nur wenn es jemand für diesen Neustart ankreuzt.
/// </summary>
/// <param name="Kind">key: geschützt, Bastion hat den Schlüssel. nokey: geschützt, ohne Schlüssel. unknown: der Stand fehlt.</param>
public sealed record OfflineRisk(string Kind, string Drive)
{
    public const string Key = "key", NoKey = "nokey", Unknown = "unknown";
    /// <summary>Angabe im Auftrag: Der Benutzer kennt den Hinweis.</summary>
    public const string Checked = "bitLockerChecked";
    /// <summary>Angabe im Auftrag: BitLocker bis zum nächsten Neustart anhalten, damit Windows nicht nach dem Schlüssel fragt. Braucht das Recht „BitLocker: Schutz anhalten und fortsetzen“.</summary>
    public const string Suspend = "suspendBitLocker";
    public const string Held = "Bastion hält BitLocker dafür bis zum nächsten Neustart an. Das Laufwerk bleibt verschlüsselt, lässt sich in dieser Zeit aber ohne Schlüssel lesen. Danach läuft der Schutz von selbst weiter.";

    /// <summary>Anhalten lässt sich nur, was sicher geschützt ist.</summary>
    public bool CanSuspend => Kind != Unknown;

    public string Text => Kind switch
    {
        Key => $"Das Systemlaufwerk {Drive} ist mit BitLocker geschützt. Beim Start kann Windows den Wiederherstellungsschlüssel verlangen. Den muss jemand direkt am Gerät eingeben, bis dahin bleibt es stehen. Bastion hat den aktuellen Schlüssel gespeichert, er steht am Gerät im Menü „…“ unter „BitLocker“. Halte ihn bereit.",
        NoKey => $"Das Systemlaufwerk {Drive} ist mit BitLocker geschützt. Beim Start kann Windows den Wiederherstellungsschlüssel verlangen. Den muss jemand direkt am Gerät eingeben, bis dahin bleibt es stehen. Achtung: Bastion hat dazu keinen Schlüssel gespeichert. Ohne ihn kommt danach niemand mehr an das Gerät und seine Daten. Sichere den Schlüssel vorher.",
        _ => "Bastion weiß nicht, ob das Systemlaufwerk mit BitLocker geschützt ist. Falls ja, kann Windows beim Start den Wiederherstellungsschlüssel verlangen. Den muss jemand direkt am Gerät eingeben, bis dahin bleibt es stehen. Sieh vorher nach, ob du ihn hast.",
    };

    public string Refusal => $"{Text} Zeig das dem Benutzer. Soll die Prüfung trotzdem starten, schick in „data“ die Angabe „{Checked}“: true mit.{(CanSuspend ? $" Mit „{Suspend}“: true hält Bastion BitLocker für diesen Neustart an, dann fragt Windows nicht nach dem Schlüssel." : "")}";

    public static bool Concerns(string? area, string? op) => area == AvArea.Area && op == AvArea.Offline;
    public static bool Confirmed(JsonObject? data) => On(data, Checked) || Suspends(data);
    public static bool Suspends(JsonObject? data) => On(data, Suspend);
    private static bool On(JsonObject? data, string key) => data?[key] is JsonValue v && (v.TryGetValue(out bool b) ? b : v.ToString() == "true");

    /// <returns>Warum es die Prüfung auf diesem Gerät gar nicht gibt, null = es gibt sie.</returns>
    public static string? Never(AgentEntity agent)
        => agent.OsPlatform != "windows" ? null : AvArea.NoOffline(agent.OsDescription.Contains("Server", StringComparison.OrdinalIgnoreCase), agent.Architecture.Contains("arm", StringComparison.OrdinalIgnoreCase));

    public static async Task<OfflineRisk?> ForAsync(BastionDbContext db, BitLockerKeys keys, Guid agentId, CancellationToken ct)
    {
        if (await db.Agents.AsNoTracking().Where(a => a.Id == agentId && a.OsPlatform == "windows").Select(a => new { a.DrivesJson, a.BitLockerIssueJson }).FirstOrDefaultAsync(ct) is not { } agent) return null;
        var rows = await db.BitLockerKeys.AsNoTracking().Where(k => k.AgentId == agentId && k.Current).ToListAsync(ct);
        List<DriveDto>? drives = null;
        try { drives = string.IsNullOrEmpty(agent.DrivesJson) ? null : JsonSerializer.Deserialize<List<DriveDto>>(agent.DrivesJson); } catch (JsonException) { }
        return Judge(drives?.FirstOrDefault(d => d.IsSystem && d.Name.Length > 0)?.Name ?? "C:", rows, BitLockerIssue.Read(agent.BitLockerIssueJson)?.Kind, r => keys.Reveal(r) is not null);
    }

    /// <param name="readable">Lässt sich der gespeicherte Schlüssel noch entschlüsseln?</param>
    internal static OfflineRisk? Judge(string drive, IReadOnlyCollection<BitLockerKeyEntity> rows, string? issue, Func<BitLockerKeyEntity, bool> readable)
    {
        drive = drive.TrimEnd('\\');
        var mine = rows.Where(r => r.Drive.TrimEnd('\\').Equals(drive, StringComparison.OrdinalIgnoreCase)).ToList();
        if (mine.Count == 0) return issue is BitLockerIssueDto.Feature or BitLockerIssueDto.Unavailable ? null : new(Unknown, drive);
        if (mine.Exists(r => r.Protected == true)) return new(mine.Exists(r => r.Secret is not null && readable(r)) ? Key : NoKey, drive);
        // Angehalten oder nicht verschlüsselt: Windows fragt nicht.
        return mine.TrueForAll(r => r.Protected == false) ? null : new(Unknown, drive);
    }
}
