using System.Text.Json;
using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Aufträge an einen Dienst: prüfen, für den Activity Feed beschreiben und den neuen Stand ablegen.</summary>
public static class ServiceOrders
{
    public const string AuditPrefix = ServerServices.Prefix;
    public static string Audit(ServerService service, ServiceOp op) => $"{AuditPrefix}{service.Key}.{op.Key}";

    public static (ServerService Service, ServiceOp Op)? OfAudit(string action)
    {
        if (!action.StartsWith(AuditPrefix, StringComparison.Ordinal) || action.IndexOf('.', AuditPrefix.Length) is not (> 0 and var dot)) return null;
        return ServerServices.FindAny(action[AuditPrefix.Length..dot]) is { } service && service.Op(action[(dot + 1)..]) is { } op ? (service, op) : null;
    }

    public static Dictionary<string, string> Args(ServerService service, ServiceOp op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values)
        => new() { ["service"] = service.Key, ["op"] = op.Key, ["ids"] = JsonSerializer.Serialize(ids), ["values"] = JsonSerializer.Serialize(values) };

    /// <summary>Passt der Auftrag zu den Zeilen, so wie Bastion sie zuletzt gesehen hat? Zeilen, die Bastion noch nicht kennt, prüft das Gerät.</summary>
    /// <returns>Grund in einfachen Worten, null = in Ordnung.</returns>
    public static string? Refuse(ServiceOp op, IReadOnlyList<string> ids, ServiceStateDto? state)
    {
        if (op.Table.Length == 0 && state is not null && !ServiceRules.Fits(op.When, state.Facts)) return op.Why.Length > 0 ? op.Why : $"„{op.Title.TrimEnd(' ', '…')}“ geht gerade nicht. Frag den Stand neu ab, falls er sich geändert hat.";
        if (op.Query || op.Create || op.Table.Length == 0 || state?.Tables.GetValueOrDefault(op.Table) is not { } rows) return null;
        var wanted = ids.ToHashSet(StringComparer.Ordinal);
        foreach (var row in rows.Where(r => r.GetValueOrDefault("id") is string id && wanted.Contains(id)))
        {
            var title = InsightBuilder.Text(row, "title");
            if (row.GetValueOrDefault("locked") is string { Length: > 0 } why) return $"„{title}“ lässt sich hier nicht ändern. {why}";
            if (!ServiceRules.Fits(op.When, row)) return op.Why.Length > 0 ? $"„{title}“: {op.Why}" : $"„{op.Title.TrimEnd(' ', '…')}“ geht bei „{title}“ gerade nicht. Frag den Stand neu ab, falls er sich geändert hat.";
        }
        return null;
    }

    /// <summary>Einzelheiten für den Activity Feed: welche Zeilen, welche Angaben. Kennwörter stehen nie darin.</summary>
    public static string Describe(ServerService service, ServiceOp op, IReadOnlyList<string> ids, IReadOnlyDictionary<string, string> values, ServiceStateDto? state)
    {
        string Title(string table, string id) => state?.Tables.GetValueOrDefault(table)?.FirstOrDefault(r => r.GetValueOrDefault("id") as string == id) is { } row && InsightBuilder.Text(row, "title") is { Length: > 0 } title ? title : id;
        var parts = new List<string>();
        if (ids.Count > 0) parts.Add(InsightBuilder.Names(ids.Select(i => Title(op.Table, i)), 10));
        foreach (var f in op.Fields)
        {
            if (values.GetValueOrDefault(f.Key) is not { Length: > 0 } value) continue;
            var shown = f.Type switch
            {
                "secret" => "(nicht gespeichert)",
                "bool" => value == "1" ? "Ja" : "Nein",
                "choice" => f.Choices?.FirstOrDefault(c => c.Key == value)?.Title ?? value,
                "id" when f.Rows.Length > 0 => Title(f.Rows, value),
                "lines" => string.Join(", ", value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
                _ => value,
            };
            parts.Add($"{f.Title.Split(" (")[0]}: {(shown.Length > 300 ? shown[..300] + " …" : shown)}");
        }
        return parts.Count == 0 ? service.Title : string.Join(", ", parts);
    }

    /// <summary>Der Agent liest den Dienst nach jeder Änderung neu. Dieser Stand ersetzt den im Inventar.</summary>
    public static async Task<bool> StoreAsync(BastionDbContext db, Guid agentId, ServerService service, ServiceReplyDto? reply, DateTimeOffset at, CancellationToken ct)
    {
        if (reply?.State is not { } state) return false;
        await SnapshotStore.SaveAsync(db, agentId, service.Kind, ServiceStore.Write(state), at, ct);
        return true;
    }
}
