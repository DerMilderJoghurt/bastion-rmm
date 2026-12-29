using Bastion.Server.Agents;
using Bastion.Server.Data;
using Bastion.Server.Updates;
using Bastion.Server.Users;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Remote;

/// <summary>Ist auf dem PC des Technikers ein Agent, baut der die Verbindung auf und das Zusatzprogramm muss nicht installiert werden.</summary>
public sealed class ConnectLauncher(AgentActionService actions, AgentToolCatalog tools, IHubContext<AgentHub, IAgentHubClient> hub,
    IServiceScopeFactory scopes, ConnectStore store, ILogger<ConnectLauncher> logger)
{
    /// <summary>
    /// Windows Server scheidet aus: Dort arbeiten mehrere Personen, das VPN gälte für alle. Unter Linux und macOS (ab 0.53.0)
    /// nimmt der Agent Links nur an, wenn das Gerät eine grafische Oberfläche hat.
    /// </summary>
    public static bool CanBeOwnComputer(AgentEntity a) => a.OsPlatform switch
    {
        "windows" => a.Architecture == "x64" && !a.ServerLike && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.ConnectMinVersion),
        // Linux gilt überall als Server. Ein Arbeitsplatz ist es mit Oberfläche, solange niemand es von Hand als Server einträgt.
        "linux" => a.SmallJson is null && a.DeviceTypeOverride != "Server" && !AgentEntity.NetworkTypes.Contains(a.DeviceType) && AgentFeatures.HasDesktop(a) && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.ConnectUnixMinVersion),
        "macos" => a.SmallJson is null && AgentFeatures.Supports(a.AgentVersion, AgentFeatures.ConnectUnixMinVersion),
        _ => false,
    };

    /// <summary>Linux und macOS brauchen das Programm schon, bevor der erste Link kommt: Es nimmt ihn entgegen. Ohne Oberfläche lädt der Agent es nicht.
    /// Windows zeigt damit ab Agent 0.65.0 die Rückfrage beim Deinstallieren.</summary>
    public static bool NeedsProgramAhead(string? runtimeIdentifier, string? agentVersion)
        => runtimeIdentifier is not null && (runtimeIdentifier.StartsWith("linux-", StringComparison.Ordinal) || runtimeIdentifier.StartsWith("osx-", StringComparison.Ordinal))
           && AgentFeatures.Supports(agentVersion, AgentFeatures.ConnectUnixMinVersion)
           || runtimeIdentifier == "win-x64" && AgentFeatures.Supports(agentVersion, AgentFeatures.UninstallQuestionMinVersion);

    /// <summary>Unter Linux und macOS kommt das Angebot schon mit dem Inventar.</summary>
    private async Task OfferToolAsync(Guid agentId, string? platform = "windows")
    {
        if (platform == "windows" && tools.Offer(AgentToolCatalog.Connect, "win-x64") is { } offer)
            await hub.Clients.Group(AgentHub.GroupFor(agentId)).OfferTools([offer]);
    }

    /// <summary>
    /// Ein Link ging auf einem PC mit Agent auf (ab 0.51.0): Dort sitzt der Benutzer. Der Agent fragt beim ersten Mal selbst
    /// nach, der Server prüft vorher, ob dieser PC überhaupt in Frage kommt.
    /// </summary>
    public async Task<ConnectLinkInfo?> OpenedAsync(string ticket, Guid computer, BastionDbContext db, CancellationToken ct)
    {
        if (store.ByTicket(ticket) is not { } session) return null;
        var pc = await db.Agents.AsNoTracking().Include(a => a.Site).FirstOrDefaultAsync(a => a.Id == computer, ct);
        if (pc is null || !session.TryOpenOn(computer, pc.Hostname, remember: pc.OsPlatform == "windows")) return null;
        var access = new EffectiveAccess(await UserAccess.LoadGrantsAsync(db, session.UserId, ct));
        var refused = computer == session.AgentId ? "Das ist der PC, an dem du gerade sitzt."
            : !CanBeOwnComputer(pc) ? $"Von {pc.Hostname} aus geht das nicht, nötig ist ein PC mit Windows (x64), Linux oder macOS und aktuellem Agent."
            : !access.Has(Permissions.DevicesView, pc.Site?.CustomerId) ? "Der Agent auf diesem PC gehört zu einem Kunden, den du in Bastion nicht sehen darfst. Nimm hier „Bastion Connect“." : null;
        if (refused is null && session.Own && !AgentFeatures.Supports(pc.AgentVersion, OwnComputers.MinVersion))
            refused = $"Auf diesem Computer ist Agent {pc.AgentVersion} installiert, dafür braucht er mindestens {OwnComputers.MinVersion}. Das Update kommt von selbst, danach geht es.";
        if (refused is null) await OfferToolAsync(computer, pc.OsPlatform); // mit ihm stellt der Agent auch die Rückfrage
        if (refused is null) return new ConnectLinkInfo(session.UserId.ToString(), session.UserName, session.Mode, ConnectModes.Label(session.Mode), session.Own ? pc.Hostname : session.DeviceName);
        session.Finish("error", refused);
        return null;
    }

    public async Task AnsweredAsync(string ticket, string? account, string? error, Guid computer, BastionDbContext db, AuditLog audit)
    {
        if (store.ByTicket(ticket) is not { } session || session.Computer?.Id != computer) return;
        var pc = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == computer);
        if (pc is null) return;
        if (string.IsNullOrWhiteSpace(account))
        {
            var message = string.IsNullOrWhiteSpace(error) ? session.Own ? "Der Computer hat nicht geantwortet." : "Dein PC konnte die Verbindung nicht starten." : error.Length > 300 ? error[..300] : error;
            if (!session.Computer.Allowed) await audit.WriteAsAsync(session.UserId, session.UserName, "connect.link", pc, error: message);
            session.Finish("error", message);
            return;
        }
        account = OwnComputers.Short(account, 256);
        await OwnComputers.LinkAsync(db, audit, session.UserId, session.UserName, pc, account);
        session.Allow();
        if (session.Own) session.Added(pc.Hostname, account);
        await OfferToolAsync(computer, pc.OsPlatform);
    }

    /// <summary>Fragt am ausgesuchten Gerät, ob es ein Computer dieses Benutzers werden soll (ab 0.108.0). Die Seite fragt den Stand ab.</summary>
    public void Ask(ConnectSession session) => _ = Task.Run(async () =>
    {
        var userId = new Dictionary<string, string> { ["userId"] = session.UserId.ToString() };
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            if (await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == session.AgentId) is not { } pc) { session.Finish("error", "Das Gerät gibt es nicht mehr."); return; }
            await OfferToolAsync(pc.Id, pc.OsPlatform);
            var args = new Dictionary<string, string>(userId) { ["userName"] = session.UserName, ["seconds"] = ((int)OwnComputers.AskTime.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            var result = await actions.RunAsync(pc.Id, AgentActions.ConnectLink, args, session.UserName, CancellationToken.None);
            var account = OwnComputers.Short(result.Output, 256);
            if (!result.Ok || account.Length == 0)
            {
                logger.LogInformation("{Hostname} wird kein Computer von {User}: {Reason}", pc.Hostname, session.UserName, result.Message);
                if (!session.Finished) await audit.WriteAsAsync(session.UserId, session.UserName, "connect.link", pc, error: result.Message);
                session.Finish("error", result.Message);
                return;
            }
            // Wer in Bastion abgebrochen hat, bekommt den Computer auch dann nicht, wenn dort noch jemand zustimmt.
            if (!session.Finished) await OwnComputers.LinkAsync(db, audit, session.UserId, session.UserName, pc, account);
            if (session.Finished || !session.Added(pc.Hostname, account))
            {
                await db.UserComputers.Where(c => c.UserId == session.UserId && c.AgentId == pc.Id).ExecuteDeleteAsync();
                logger.LogInformation("{Hostname}: Zustimmung verworfen, {User} hatte schon abgebrochen", pc.Hostname, session.UserName);
                await actions.RunAsync(pc.Id, AgentActions.ConnectUnlink, userId, session.UserName, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Rückfrage an {AgentId} gescheitert", session.AgentId);
            session.Finish("error", "Das Gerät ließ sich nicht fragen. Bitte noch einmal versuchen.");
        }
    });

    /// <summary>Läuft im Hintergrund weiter, die Seite fragt den Stand der Verbindung ab.</summary>
    public void Start(ConnectSession session, Guid computer) => _ = Task.Run(async () =>
    {
        session.StartOn(computer);
        try
        {
            await OfferToolAsync(computer);
            var args = new Dictionary<string, string> { ["userId"] = session.UserId.ToString(), ["mode"] = session.Mode, ["ticket"] = session.Ticket };
            var result = await actions.RunAsync(computer, AgentActions.ConnectOpen, args, session.UserName, CancellationToken.None);
            if (result.Ok) return;
            if (result.Output == OwnComputerResults.NotLinked)
            {
                // Agent neu installiert: Die Zustimmung auf dem PC ist weg, also auch hier.
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BastionDbContext>().UserComputers
                    .Where(c => c.UserId == session.UserId && c.AgentId == computer).ExecuteDeleteAsync();
            }
            session.Finish("error", result.Message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Verbindung {Session} ließ sich auf {Computer} nicht starten", session.Id, computer);
            session.Finish("error", "Dein PC konnte die Verbindung nicht starten.");
        }
    });
}
