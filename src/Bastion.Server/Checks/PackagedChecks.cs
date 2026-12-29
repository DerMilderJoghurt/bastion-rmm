using Bastion.Server.Data;
using Bastion.Server.Users;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Checks;

/// <summary>Was man an einem Gerät mit Checks aus einem Paket tun kann: ausschalten, auslassen, abkoppeln, wieder verknüpfen. Gilt seit 0.83.0 für Geräte mit und ohne Agent.</summary>
public sealed class PackagedChecks(BastionDbContext db, CheckService checks, AuditLog audit, UserAccess access)
{
    /// <param name="Network">Netzwerkgerät ohne Agent.</param>
    /// <param name="Publish">Sagt dem messenden Gerät Bescheid.</param>
    public sealed record Place(Guid Id, bool Network, AuditTarget Target, string By, IReadOnlyList<DeviceCheck> All, Func<Task> Publish);
    public sealed record Answer(bool Ok, string Message, object? Extra = null);

    private const string Gone = "Diesen Check gibt es hier nicht mehr. Bitte die Seite neu laden.";
    public static string Short(IEnumerable<string> names) => string.Join(", ", names) is var text && text.Length > 300 ? text[..299] + "…" : text;
    private static string Names(IEnumerable<DeviceCheck> list) => Short(list.Select(c => c.Check.Name));

    /// <summary>Angaben zum Paket in der Zeile der Liste.</summary>
    /// <param name="packages">Darf Pakete sehen.</param>
    /// <param name="assignments">Darf Zuweisungen sehen.</param>
    public static object? PackageOf(DeviceCheck c, bool packages, bool assignments) => c.Package is null ? null : new
    {
        id = c.Package.Id, name = c.Package.Name, everywhere = c.Package.Everywhere, href = packages ? $"/check-packages/{c.Package.Id}#check-{c.Check.Id}" : null,
        assignment = c.Assignment is null ? null : new { name = c.Assignment.Name, href = assignments ? c.Assignment.Href : null },
    };
    public static object? DetachedOf(DeviceCheck c, IReadOnlyList<DeviceCheck> all) => c.Check.DetachedFrom is null ? null : new { name = c.Check.DetachedFrom, problem = AttachProblem(c.Check, all) };

    /// <summary>Warum sich ein abgekoppelter Check nicht wieder verknüpfen lässt, null = geht.</summary>
    private static string? AttachProblem(CheckEntity check, IReadOnlyList<DeviceCheck> all)
        => all.Any(c => c.Removed && c.Check.Id == check.DetachedCheckId) ? null : "Das Paket gilt für dieses Gerät nicht mehr oder enthält diesen Check nicht mehr.";

    public async Task<Answer> ToggleAsync(Place at, IReadOnlySet<Guid> wanted, bool on, CancellationToken ct)
    {
        // Im Paket ausgeschaltete gehen nur dort wieder an.
        var chosen = at.All.Where(c => !c.Removed && wanted.Contains(c.Check.Id) && c.Enabled != on && (c.Package is null || c.Check.Enabled)).ToList();
        if (chosen.Count == 0) return at.All.Any(c => wanted.Contains(c.Check.Id) && c is { Package: not null, Check.Enabled: false }) && on ? new(false, "Der Check ist im Paket nicht freigegeben.") : new(true, on ? "Eingeschaltet." : "Ausgeschaltet.");
        foreach (var c in chosen)
            if (c.Package is not null) (await checks.OverrideAsync(db, c.Check.Id, at.Id, at.By, ct)).Paused = !on;
            else if (await db.Checks.FirstOrDefaultAsync(x => x.Id == c.Check.Id, ct) is { } own) (own.Enabled, own.UpdatedUtc, own.UpdatedBy) = (on, DateTimeOffset.UtcNow, at.By);
        await db.SaveChangesAsync(ct);
        await at.Publish();
        await audit.WriteAsync(on ? "check.on" : "check.off", at.Target, Names(chosen), ct);
        return new(true, on ? "Eingeschaltet." : "Ausgeschaltet.");
    }

    /// <summary>Eigene landen im Papierkorb. Checks aus einem Paket bleiben dort und werden nur an diesem Gerät ausgelassen.</summary>
    public async Task<Answer> DeleteAsync(Place at, IReadOnlySet<Guid> wanted, CancellationToken ct)
    {
        var chosen = at.All.Where(c => !c.Removed && wanted.Contains(c.Check.Id)).ToList();
        if (chosen.Count == 0) return new(false, "Diesen Check gibt es nicht mehr.");
        await CheckTrash.PutAsync(db, checks, at.Id, [.. chosen.Select(c => c.Check.Id)], [.. chosen.Where(c => c.Package is not null).Select(c => c.Check.Id)], at.By, DateTimeOffset.UtcNow, ct);
        await at.Publish();
        await audit.WriteAsync("check.delete", at.Target, Names(chosen), ct);
        return new(true, chosen.Count == 1 ? $"„{chosen[0].Check.Name}“ liegt jetzt im Papierkorb." : $"{chosen.Count} Checks liegen jetzt im Papierkorb.");
    }

    /// <param name="restored">Läuft, bevor die Geräte Bescheid bekommen.</param>
    public async Task<Answer> RestoreAsync(Place at, IReadOnlySet<Guid> wanted, Func<IReadOnlyList<CheckEntity>, Task>? restored, CancellationToken ct)
    {
        var own = await CheckTrash.Of(db, at.Id).Where(c => wanted.Contains(c.Id)).ToListAsync(ct);
        var packed = (await CheckTrash.LeftOutAsync(db, at.Id, at.All, ct)).Where(c => wanted.Contains(c.Check.Id)).ToList();
        if (own.Count + packed.Count == 0) return new(false, "Diesen Check gibt es nicht mehr.");
        if (await CheckTrash.RestoreAsync(db, at.Id, own, ct) is { } problem) return new(false, problem);
        var back = packed.Select(c => c.Check.Id).ToList();
        await db.CheckOverrides.Where(o => o.AgentId == at.Id && back.Contains(o.CheckId)).ExecuteDeleteAsync(ct);
        if (restored is not null) await restored(own);
        await at.Publish();
        List<string> names = [.. own.Select(c => c.Name), .. packed.Select(c => c.Check.Name)];
        await audit.WriteAsync("check.restore", at.Target, Short(names), ct);
        return new(true, names.Count == 1 ? $"„{names[0]}“ ist wiederhergestellt." : $"{names.Count} Checks sind wiederhergestellt.");
    }

    /// <param name="input">Beim Bearbeiten: Abgekoppelt wird erst mit dem Speichern, in einem Schritt mit den neuen Angaben.</param>
    public async Task<Answer> DetachAsync(Place at, Guid check, CheckService.Input? input, CancellationToken ct)
    {
        if (at.All.FirstOrDefault(c => c.Check.Id == check && c is { Removed: false, Package: not null }) is not { } source || input?.Sensor is { } sensor && sensor != source.Check.Sensor) return new(false, Gone);
        var (own, problem) = await checks.DetachAsync(db, source, at.Id, at.By, ct, input, at.Network);
        if (own is null) return new(false, problem!);
        await at.Publish();
        await audit.WriteAsync("check.detach", at.Target, $"{source.Check.Name}, bisher aus „{own.DetachedFrom}“", ct);
        if (input is not null && checks.Compare(source.Check, own) is { Count: > 0 } changes) await audit.WriteAsync("check.update", at.Target, $"{own.Name}: {CheckViews.Words(changes)}", ct);
        if (input is not null && source.Enabled != own.Enabled) await audit.WriteAsync(own.Enabled ? "check.on" : "check.off", at.Target, own.Name, ct);
        return new(true, input is null ? "Vom Paket abgekoppelt. Änderungen am Paket gelten hier nicht mehr." : "Gespeichert und vom Paket abgekoppelt. Änderungen am Paket gelten hier nicht mehr.", new { id = own.Id });
    }

    private async Task<(CheckEntity? Own, DeviceCheck? Source, string? Problem)> AttachTargetAsync(Place at, Guid check, CancellationToken ct)
    {
        if (await db.Checks.AsNoTracking().FirstOrDefaultAsync(c => c.Id == check && (c.AgentId == at.Id || c.NetworkDeviceId == at.Id) && c.DetachedFrom != null, ct) is not { } own) return (null, null, "Diesen Check gibt es nicht mehr.");
        return at.All.FirstOrDefault(c => c.Removed && c.Check.Id == own.DetachedCheckId) is { } source ? (own, source, null) : (null, null, AttachProblem(own, at.All)!);
    }

    /// <summary>Vorschau: Was sich ändert, wenn der Check wieder dem Paket folgt.</summary>
    public async Task<object> PreviewAsync(Place at, Guid check, CancellationToken ct)
    {
        var (own, source, problem) = await AttachTargetAsync(at, check, ct);
        return own is null ? new { ok = false, message = problem, extra = (object?)null } : new { ok = true, package = new { name = source!.Package!.Name }, off = own.Enabled && !source.Check.Enabled, differences = CheckViews.Differences(checks, own, source.Check) };
    }

    public async Task<Answer> AttachAsync(Place at, Guid check, CancellationToken ct)
    {
        var (own, source, problem) = await AttachTargetAsync(at, check, ct);
        if (own is null) return new(false, problem!);
        await CheckService.AttachAsync(db, own.Id, source!.Check.Id, at.Id, ct);
        await at.Publish();
        var changes = checks.Compare(own, source.Check);
        await audit.WriteAsync("check.attach", at.Target, $"{source.Check.Name}, wieder aus „{source.Package!.Name}“{(changes.Count > 0 ? $" ({CheckViews.Words(changes)})" : "")}", ct);
        return new(true, $"Wieder mit „{source.Package.Name}“ verknüpft.", new { id = source.Check.Id });
    }

    // ---------- Zertifikat der Fernwartungskarte ----------

    /// <param name="certificate">Der neue Fingerabdruck, so wie er auf der Seite stand. Leer = das gemerkte vergessen.</param>
    public async Task<Answer> CertificateAsync(Place at, Guid check, string? certificate, CancellationToken ct)
    {
        if (at.All.FirstOrDefault(c => !c.Removed && c.Check.Id == check) is not { } found) return new(false, Gone);
        var wanted = string.IsNullOrEmpty(certificate) ? null : CardCertificate.Clean(certificate) ?? "";
        if (!await checks.SetCertificateAsync(db, found, at.Id, wanted, at.By, ct)) return new(false, "Die Karte zeigt inzwischen ein anderes Zertifikat. Bitte sieh noch einmal nach.");
        await at.Publish();
        await audit.WriteAsync(wanted is null ? "check.certificate.forget" : "check.certificate", at.Target, wanted is null ? found.Check.Name : $"{found.Check.Name}: {wanted}", ct);
        return new(true, wanted is null ? "Vergessen. Bastion merkt sich bei der nächsten Messung das Zertifikat, das die Karte dann zeigt." : "Neues Zertifikat bestätigt. Der Check misst gleich noch einmal.");
    }

    // ---------- Im Paket bearbeiten ----------

    private static DeviceCheck? Inside(Place at, Guid check) => at.All.FirstOrDefault(c => c.Check.Id == check && c is { Removed: false, Package: not null });

    public async Task<object> InPackageAsync(Place at, Guid check, CancellationToken ct) => Inside(at, check) is not { } found ? new { ok = false, message = Gone, extra = (object?)null }
        : new { ok = true, package = new { id = found.Package!.Id, name = found.Package.Name }, devices = await checks.DevicesOfAsync(db, found.Check, found.Package, ct), edit = CheckViews.Edit(found.Check) };

    public async Task<Answer> SaveInPackageAsync(Place at, CheckService.Input input, CancellationToken ct)
    {
        if (Inside(at, input.Id ?? default) is not { } found) return new(false, Gone);
        if (await db.Checks.FirstOrDefaultAsync(c => c.Id == found.Check.Id, ct) is not { } check) return new(false, "Diesen Check gibt es nicht mehr.");
        if (Library.ScriptIndex.Changes(check.Sensor, input.Settings, check) && !(await access.GetAsync(ct)).HasGlobal(Permissions.LibraryRun)) return new(false, Library.ScriptIndex.NeedsRun);
        if (checks.Fill(check, input with { Sensor = check.Sensor }) is { } problem) return new(false, problem);
        (check.UpdatedUtc, check.UpdatedBy) = (DateTimeOffset.UtcNow, at.By);
        await db.SaveChangesAsync(ct);
        await checks.RefreshAsync(db, ct);
        var changes = checks.Compare(found.Check, check).ToList();
        if (found.Check.Enabled != check.Enabled) changes.Add(("Aktiv", found.Check.Enabled ? "an" : "aus", check.Enabled ? "an" : "aus"));
        if (changes.Count > 0) await audit.WriteAsync("checkpackage.update", found.Package!, $"{check.Name}: {CheckViews.Words(changes)}", ct);
        return new(true, "Für alle Geräte gespeichert.");
    }
}
