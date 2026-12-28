using Bastion.Server.Data;
using Bastion.Server.Demo;
using Bastion.Server.Upkeep;
using Bastion.Server.Upkeep.Updater;
using Bastion.Server.Users;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Bastion.Server.Pages.Settings;

/// <summary>Reiter „Wartung“ (ab 0.75.0): Bastion sichern, zurückspielen, nach Updates suchen, aktualisieren und neu starten.</summary>
[RequirePermission(Permissions.SystemMaintainView, global: true)]
public sealed class MaintenanceModel(BastionDbContext db, BackupService backups, UpdateChecks checks, UpdateService updates, UpkeepFolders folders, DemoMode demo, TimeProvider time) : PageModel
{
    public IReadOnlyList<StoredBackup> Backups { get; private set; } = [];
    public UpdateReport? Report { get; private set; }
    public DockerView Docker { get; private set; } = new(false);
    /// <summary>Wie das letzte Update ausging. Nach zwei Wochen steht es nur noch im Activity Feed.</summary>
    public UpdateState? Update { get; private set; }
    public RestoreResult? Restore { get; private set; }
    public long? Free { get; private set; }
    public bool Busy => backups.Busy;

    /// <summary>Ein Hinweis aus dem Compose-Dateien-Teil gilt, bis das Image dort stimmt. Nachsehen kann Bastion das nicht.</summary>
    private static readonly TimeSpan Shown = TimeSpan.FromDays(14);

    public async Task OnGetAsync(CancellationToken ct)
    {
        if (demo.Enabled)
        {
            (Backups, Report, Docker) = (DemoUpkeep.Backups(time.GetUtcNow()), DemoUpkeep.Report(time.GetUtcNow()), DemoUpkeep.Docker);
            return;
        }
        Backups = backups.List();
        Report = await checks.LastAsync(db, ct);
        Docker = await updates.ViewAsync(ct);
        Free = backups.Free();
        if (updates.State is { Done: true } state && time.GetUtcNow() - state.AtUtc < Shown) Update = state;
        if (UpkeepFolders.Load<RestoreResult>(folders.Result) is { Rollback: false } result && time.GetUtcNow() - result.FinishedUtc < Shown) Restore = result;
    }
}
