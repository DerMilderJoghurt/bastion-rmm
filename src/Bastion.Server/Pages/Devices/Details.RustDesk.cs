using Bastion.Server.Data;
using Bastion.Server.RustDesk;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Pages.Devices;

/// <summary>RustDesk am Gerät (ab 0.62.0): installieren, verbinden, Zugriff festlegen und über ein schon vorhandenes RustDesk entscheiden.</summary>
public sealed partial class DetailsModel
{
    /// <param name="Own">Eigene Einstellung des Geräts, null = wie beim Kunden bzw. global.</param>
    /// <param name="Inherited">Was ohne eigene Einstellung gälte.</param>
    /// <param name="Blocked">Warum der Knopf gerade nicht geht, sonst null.</param>
    /// <param name="InstallProblem">Warum sich RustDesk hier nicht installieren lässt, sonst null.</param>
    /// <param name="RemoveProblem">Warum es sich nicht deinstallieren lässt, sonst null.</param>
    /// <param name="Remote">Zugriff laut Fernwartung, wenn RustDesk ihn von dort übernimmt.</param>
    /// <param name="Foreign">RustDesk war schon vor Bastion da.</param>
    public sealed record RustDeskView(string Access, string? Own, string Inherited, string? Choice, string? State, string? Id, string? Version, string? Message, bool Foreign, bool HasPassword, bool Connect, string? Blocked, bool Wanted, bool Removing, string? InstallProblem, string? RemoveProblem, string? Remote = null)
    {
        public bool ShowButton => Connect && Access != RustDeskRule.Off && !Removing && (Wanted || Foreign);
        /// <summary>Noch nicht da und nicht vorgemerkt.</summary>
        public bool ShowInstall => Access != RustDeskRule.Off && !Wanted && !Foreign;
        /// <summary>Beim vorhandenen RustDesk zählt dessen eigene Einstellung, Bastion kennt nur das eingetragene Passwort.</summary>
        public bool Ask => Choice == RustDeskService.UseExisting ? !HasPassword : Access == RustDeskRule.Ask;
        public bool Undecided => Foreign && Choice is null && Access != RustDeskRule.Off;
    }

    public RustDeskView? RustDesk { get; private set; }
    public bool CanRustDeskManage { get; private set; }
    public bool CanRustDeskPasswords { get; private set; }

    private async Task LoadRustDeskAsync(AgentEntity agent, EffectiveAccess access, Guid? customer, CancellationToken ct)
    {
        if (agent.SmallJson is not null || !RustDeskPackages.Exists(agent.OsPlatform, agent.Architecture)) return;
        CanRustDeskManage = access.Has(Permissions.Any.RustDeskManage, customer);
        CanRustDeskPasswords = access.Has(Permissions.RustDeskPasswords, customer);
        var row = await db.RustDeskDevices.AsNoTracking().FirstOrDefaultAsync(r => r.AgentId == agent.Id, ct);
        var rule = rustDesk.RuleFor(agent);
        var remote = (await rustDesk.RemoteAsync(db, [agent], ct))?[agent.Id];
        RustDesk = new(RustDeskService.Effective(rule, agent, row?.Access, remote), row?.Access, RustDeskService.Effective(rule, agent, null, remote), row?.Choice, row?.State, row?.RustDeskId, row?.Version, row?.Message,
            row?.Choice is not null || row?.State == RustDeskState.Present, row?.ExistingSecret is not null, access.Has(Permissions.RustDeskConnect, customer), BlockedReason(agent, rule, row),
            row?.Wanted == true, row?.Removing == true, rustDesk.InstallProblem(agent, row), RustDeskService.RemoveProblem(agent, row), remote);
    }

    internal static string? BlockedReason(AgentEntity agent, RustDeskRule rule, RustDeskDeviceEntity? row)
    {
        if (!RustDeskService.Supports(agent)) return $"Dafür braucht das Gerät mindestens Agent {RustDeskPackages.AgentMinVersion}.";
        if (row?.Choice == RustDeskService.Leave) return "RustDesk auf diesem Gerät bleibt unberührt, so hast du es ausgewählt.";
        if (row?.Choice != RustDeskService.UseExisting && !rule.Complete) return "In den Einstellungen fehlen Adresse oder Schlüssel des RustDesk-Servers.";
        if (row?.Removing == true) return "RustDesk wird entfernt, sobald sich das Gerät meldet.";
        if (row is null or { Wanted: false, Choice: null, State: not RustDeskState.Present }) return "RustDesk ist hier nicht installiert.";
        // Mit bekannter ID geht es immer, auch wenn der Agent fehlt oder zuletzt etwas nicht geklappt hat: RustDesk läuft unabhängig von Bastion (ab 0.68.8).
        if (row.RustDeskId is not null && (row.Wanted || row.Choice == RustDeskService.UseExisting)) return null;
        return row.State switch
        {
            RustDeskState.Ready when row.RustDeskId is not null => null,
            RustDeskState.Present => "Bereits installiert. Unter „RustDesk konfigurieren“ legst du fest, wie es weitergeht.",
            RustDeskState.Installing => "RustDesk wird gerade installiert.",
            RustDeskState.Unsupported or RustDeskState.Failed or RustDeskState.Waiting => row.Message ?? "RustDesk ließ sich nicht einrichten.",
            _ => "RustDesk wird installiert, sobald sich das Gerät meldet.",
        };
    }

    public async Task<IActionResult> OnPostRustDeskAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.RustDeskConnect, track: false, ct);
        if (agent is null) return denied!;
        Response.Headers.CacheControl = "no-store";
        var row = await db.RustDeskDevices.AsNoTracking().FirstOrDefaultAsync(r => r.AgentId == id, ct);
        var rule = rustDesk.RuleFor(agent);
        var access = await rustDesk.AccessAsync(db, agent, row?.Access, ct);
        var blocked = access == RustDeskRule.Off ? "RustDesk ist für dieses Gerät aus." : BlockedReason(agent, rule, row);
        if (blocked is not null || row?.RustDeskId is not { } rustDeskId) return new JsonResult(new { ok = false, message = blocked ?? "Das Gerät hat noch keine RustDesk-ID gemeldet." });

        var existing = row.Choice == RustDeskService.UseExisting;
        var password = rustDesk.UsablePasswordOf(row, access);
        if (!existing && access == RustDeskRule.Unattended && password is null)
            return new JsonResult(new { ok = false, message = "Das Passwort lässt sich nicht lesen. Erzeuge unter „RustDesk konfigurieren“ ein neues." });
        // Erst protokollieren, dann das Passwort herausgeben.
        await HttpContext.RequestServices.GetRequiredService<WorkTimes>().NoteAsync(WorkTypes.RustDesk, agent, userAccess.UserId, CurrentUser);
        await audit.WriteAsync("rustdesk.connect", agent, $"ID {rustDeskId}, {(existing ? "vorhandenes RustDesk" : access == RustDeskRule.Ask ? "mit Abfrage" : "unbeaufsichtigt")}", ct);
        logger.LogInformation("RustDesk-Verbindung zu {Host} ({AgentId}) geöffnet von {User}", agent.Hostname, id, CurrentUser);
        return new JsonResult(new
        {
            ok = true, id = rustDeskId, password, ask = !existing && access == RustDeskRule.Ask,
            link = RustDeskService.Link(rustDeskId, existing ? null : rule, password, !existing && access == RustDeskRule.Ask),
        });
    }

    public async Task<IActionResult> OnPostRustDeskInstallAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.RustDeskManageInstall, track: false, ct);
        if (agent is null) return denied!;
        var row = await RustDeskService.RowAsync(db, id, ct);
        if (rustDesk.InstallProblem(agent, row) is { } problem) Message = problem;
        else
        {
            RustDeskService.Install(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("rustdesk.install", agent, "", ct);
            await rustDesk.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
            Message = tracker.IsConnected(id) ? "RustDesk wird jetzt installiert. Das dauert meist ein bis zwei Minuten." : "RustDesk wird installiert, sobald das Gerät online ist.";
        }
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    public async Task<IActionResult> OnPostRustDeskRemoveAsync(Guid id, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.RustDeskManageInstall, track: false, ct);
        if (agent is null) return denied!;
        var row = await db.RustDeskDevices.FirstOrDefaultAsync(r => r.AgentId == id, ct);
        if (RustDeskService.RemoveProblem(agent, row) is { } problem) Message = problem;
        else
        {
            var foreign = !row!.Wanted;
            RustDeskService.Remove(row);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync("rustdesk.remove", agent, string.Join(", ", new[] { row.RustDeskId is null ? null : $"ID {row.RustDeskId}", foreign ? "war schon vor Bastion da" : null }.OfType<string>()), ct);
            await rustDesk.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
            Message = tracker.IsConnected(id) ? "RustDesk wird jetzt deinstalliert." : "RustDesk wird deinstalliert, sobald das Gerät online ist.";
        }
        return RedirectToPage(new { id, tab = ReturnTab });
    }

    /// <summary>Speichert den Zugriff und, bei einem vorhandenen RustDesk, die Entscheidung dazu.</summary>
    public async Task<IActionResult> OnPostRustDeskSettingsAsync(Guid id, string? access, string? choice, string? password, bool renew, CancellationToken ct)
    {
        var (agent, denied) = await AuthorizeAsync(id, Permissions.Any.RustDeskManage, track: false, ct);
        if (agent is null) return denied!;
        access = string.IsNullOrEmpty(access) ? null : access;
        choice = string.IsNullOrEmpty(choice) ? null : choice;
        if (access is not (null or RustDeskRule.Ask or RustDeskRule.Unattended or RustDeskRule.Off) || choice is not (null or RustDeskService.TakeOver or RustDeskService.UseExisting or RustDeskService.Leave) || password?.Length > 200) return BadRequest();
        var row = await RustDeskService.RowAsync(db, id, ct);
        // Jede Angabe hat ihr eigenes Recht. Was gleich bleibt, braucht keins.
        if ((row.Access != access || renew && row.Secret is not null) && (await AuthorizeAsync(id, Permissions.RustDeskManageAccess, track: false, ct)).Denied is { } noAccess) return noAccess;
        if ((row.Choice != choice || choice == RustDeskService.UseExisting && !string.IsNullOrEmpty(password)) && (await AuthorizeAsync(id, Permissions.RustDeskManageAdopt, track: false, ct)).Denied is { } noAdopt) return noAdopt;
        var log = new List<(string Action, string Details)>();
        if (row.Access != access)
        {
            row.Access = access;
            log.Add(("rustdesk.access", access is null ? "wie beim Kunden bzw. global" : RustDeskRule.Label(access)));
        }
        if (row.Choice != choice)
        {
            // Nach „Übernehmen“ erst Server und Passwort von Bastion zurücknehmen lassen.
            row.Removing = row.Choice == RustDeskService.TakeOver && choice is null or RustDeskService.UseExisting;
            row.Purge = false;
            row.Choice = choice;
            log.Add((choice is null ? "rustdesk.reset" : "rustdesk." + choice, row.RustDeskId is null ? "" : $"ID {row.RustDeskId}"));
        }
        if (choice != RustDeskService.UseExisting) rustDesk.SetExistingPassword(row, null);
        else if (!string.IsNullOrEmpty(password)) rustDesk.SetExistingPassword(row, password);
        if (renew && row.Secret is not null)
        {
            row.Secret = null;
            log.Add(("rustdesk.password", ""));
        }
        await db.SaveChangesAsync(ct);
        foreach (var (action, details) in log) await audit.WriteAsync(action, agent, details, ct);
        await rustDesk.PushAsync(db, db.Agents.Where(a => a.Id == id), ct);
        Message = tracker.IsConnected(id) ? "RustDesk-Einstellungen gespeichert." : "Gespeichert. Das Gerät übernimmt es, sobald es online ist.";
        return RedirectToPage(new { id, tab = ReturnTab });
    }
}
