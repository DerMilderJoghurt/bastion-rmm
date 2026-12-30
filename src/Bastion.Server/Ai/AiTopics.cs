using System.Text.Json;
using System.Text.Json.Nodes;
using Bastion.Server.Api;
using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Ai;

/// <summary>„KI fragen“ an einem Gerät, einem Check und einem Lauf (ab 0.113.0): worum es geht, als Text für die KI. Darin steht nur, was der Benutzer selbst sehen darf.</summary>
public static class AiTopics
{
    private const int MaxText = 12_000;

    /// <param name="id">Gerät, „Gerät.Check“ oder Lauf</param>
    /// <returns>null, wenn es das nicht gibt oder der Benutzer es nicht sehen darf.</returns>
    internal static async Task<AiChats.TopicData?> FindAsync(HttpContext http, string? kind, string? id, CancellationToken ct)
    {
        if (id is null || id.Length > 100) return null;
        var (db, access) = (http.RequestServices.GetRequiredService<BastionDbContext>(), await http.RequestServices.GetRequiredService<UserAccess>().GetAsync(ct));
        async Task<(string Name, string Text)?> DeviceAsync(Guid device, string permission)
            => await UserAccess.FilterDevices(db.Agents.AsNoTracking(), access, permission).Where(a => a.Id == device).Select(a => new { a.Hostname, a.OsDescription, Site = a.Site!.Name, Customer = a.Site.Customer!.Name }).FirstOrDefaultAsync(ct) is { } a
                ? (a.Hostname, $"Gerät: {a.Hostname}\nId des Geräts: {device}\nKunde: {a.Customer}\nStandort: {a.Site}\nBetriebssystem: {a.OsDescription}") : null;
        switch (kind)
        {
            case "device" when Guid.TryParse(id, out var device):
                return await DeviceAsync(device, Permissions.DevicesView) is { } found ? new("device", id, found.Name, $"/devices/{device}", found.Text) : null;
            case "check" when id.Split('.') is [var one, var two] && Guid.TryParse(one, out var on) && Guid.TryParse(two, out var check):
                if (await DeviceAsync(on, Permissions.ChecksView) is not { } at || await db.Checks.AsNoTracking().Where(c => c.Id == check).Select(c => new { c.Name, c.Sensor }).FirstOrDefaultAsync(ct) is not { } test) return null;
                var state = await db.CheckStates.AsNoTracking().FirstOrDefaultAsync(s => s.CheckId == check && s.DeviceId == on, ct);
                var name = test.Name.Length > 0 ? test.Name : test.Sensor;
                var text = $"{at.Text}\nCheck: {name}\nId des Checks: {check}\nSensor: {test.Sensor}" + (state is null ? "" : $"\nStatus: {(Bastion.Sensors.SensorStatus)state.Status} seit {state.SinceUtc:u}\nLetzte Messung: {state.AtUtc:u}\nMeldung: {state.Message}\nWerte: {state.ValuesJson}");
                return new("check", id, $"{name} · {at.Name}", $"/devices/{on}?tab=checks", Cut(text));
            case "job" when Guid.TryParse(id, out var run):
                // Derselbe Weg wie über die API, damit auch dieselben Rechte gelten.
                var tools = http.RequestServices.GetRequiredService<McpTools>();
                var answer = await tools.CallAsync(http, McpTools.Read, new(new() { ["function"] = "get_job_run", ["arguments"] = new JsonObject { ["id"] = id } }, false, null));
                if (answer is null || answer["isError"] is JsonValue bad && bad.GetValue<bool>()) return null;
                var json = AiChats.Flat(answer);
                string title = "";
                try { title = JsonNode.Parse(json)?["run"] is JsonObject r ? $"{r["jobName"] ?? r["job"]} · {r["deviceName"] ?? r["device"]}" : ""; } catch (JsonException) { }
                return new("job", id, title.Trim(' ', '·') is { Length: > 0 } t ? t.Length > 120 ? t[..120] : t : "Job", "/jobs?tab=history", Cut($"Lauf eines Jobs, Id {run}:\n{json}"));
            default: return null;
        }
    }

    private static string Cut(string text) => text.Length > MaxText ? text[..MaxText] + "…" : text;
}
