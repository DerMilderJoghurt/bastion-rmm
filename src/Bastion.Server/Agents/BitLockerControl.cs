using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Agents;

/// <summary>Steuert BitLocker auf einem Gerät (ab 0.57.0). Verschlüsselt wird erst, wenn der Wiederherstellungsschlüssel lesbar in der Datenbank liegt.</summary>
public sealed class BitLockerControl(AgentActionService actions, BitLockerKeys keys, IServiceScopeFactory scopes, ILogger<BitLockerControl> logger)
{
    /// <summary>Ergebnis für Dialog und Activity Feed.</summary>
    public sealed record Outcome(AgentActionResult Result, string? KeyId = null);

    public async Task<(BitLockerStatusDto? Status, string? Error)> StatusAsync(Guid agentId, string user, CancellationToken ct)
    {
        var r = await actions.RunAsync(agentId, AgentActions.BitLockerStatus, new Dictionary<string, string>(), user, ct);
        if (!r.Ok) return (null, r.Message);
        BitLockerStatusDto? status;
        try { status = JsonSerializer.Deserialize<BitLockerStatusDto>(r.Output ?? "", JsonSerializerOptions.Web); }
        catch (JsonException) { status = null; }
        if (status?.Drives is null) return (null, "Die Antwort des Geräts ist unlesbar.");
        try { await InScopeAsync(async db => { await BitLockerKeys.ApplyAsync(db, agentId, status, ct); return true; }); }
        // Meldet sich gleichzeitig das Inventar, gewinnt das. Für die Anzeige zählt ohnehin die Antwort des Geräts.
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) { logger.LogDebug(ex, "BitLocker-Stand von {AgentId} nicht übernommen", agentId); }
        return (status, null);
    }

    public Task<AgentActionResult> RunAsync(Guid agentId, string op, string drive, string user, CancellationToken ct, params (string Key, string Value)[] args)
        => actions.RunAsync(agentId, AgentActions.BitLockerAction, args.Append(("drive", drive)).Append(("op", op)).ToDictionary(a => a.Item1, a => a.Item2), user, ct);

    public Task<Outcome> EncryptAsync(Guid agentId, string drive, bool full, bool test, string user, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Ab hier nicht mehr abbrechen: Schließt jemand den Tab, soll kein halber Stand zurückbleiben.
        return EncryptAsync(
            (op, args) => RunAsync(agentId, op, drive, user, CancellationToken.None, args),
            async key =>
            {
                var added = await InScopeAsync(db => keys.StoreAsync(db, agentId, drive, key, DateTimeOffset.UtcNow));
                // Eigene Verbindung, damit wirklich die Datenbank antwortet und nicht der Zwischenspeicher.
                return (added, await InScopeAsync(db => keys.IsStoredAsync(db, agentId, drive, key)));
            },
            key => InScopeAsync(async db =>
            {
                db.BitLockerKeys.RemoveRange(db.BitLockerKeys.Where(k => k.AgentId == agentId && k.Drive == drive && k.KeyId == key.Id));
                DeviceChanges.Queue(db, agentId, [new(DeviceChanges.BitLocker, DeviceChanges.Removed, $"Laufwerk {drive}, Schlüssel", key.Id)], DateTimeOffset.UtcNow);
                return await db.SaveChangesAsync();
            }),
            full, test, logger);
    }

    internal static async Task<Outcome> EncryptAsync(Func<string, (string Key, string Value)[], Task<AgentActionResult>> send,
        Func<RecoveryKeyDto, Task<(bool Added, bool Confirmed)>> store, Func<RecoveryKeyDto, Task> forget, bool full, bool test, ILogger logger)
    {
        var first = await send("prepare", []);
        if (!first.Ok) return new(first with { Output = null });
        BitLockerPreparedDto? prepared;
        try { prepared = JsonSerializer.Deserialize<BitLockerPreparedDto>(first.Output ?? "", JsonSerializerOptions.Web); }
        catch (JsonException) { prepared = null; }
        if (prepared?.Key is not { } key || !RecoveryKeyDto.IsValid(key.Id, key.Key)) return new(new(false, "Das Gerät hat keinen gültigen Wiederherstellungsschlüssel geschickt. Es wurde nichts verschlüsselt."));

        bool added = false, confirmed = false;
        try { (added, confirmed) = await store(key); }
        catch (Exception ex) { logger.LogError(ex, "BitLocker-Schlüssel {KeyId} nicht gespeichert", key.Id); }
        if (!confirmed)
        {
            await CancelAsync();
            return new(new(false, "Der Wiederherstellungsschlüssel ließ sich nicht auf dem Server sichern. Es wurde nichts verschlüsselt."), key.Id);
        }

        var started = await send("encrypt", [("keyId", key.Id), ("full", full ? "1" : "0"), ("test", test ? "1" : "0")]);
        if (!started.Ok) await CancelAsync();
        return new(started with { Output = null }, key.Id);

        // Das Gerät gibt den Schlüssel nur zurück, solange ihn das Laufwerk nicht braucht. Sonst bleibt er auch hier.
        async Task CancelAsync()
        {
            if (!prepared.Created || !(await send("cancel", [("keyId", key.Id)])).Ok || !added) return;
            try { await forget(key); }
            catch (Exception ex) { logger.LogWarning(ex, "Überzähliger BitLocker-Schlüssel {KeyId} bleibt gespeichert", key.Id); }
        }
    }

    private async Task<T> InScopeAsync<T>(Func<BastionDbContext, Task<T>> work)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<BastionDbContext>());
    }
}
