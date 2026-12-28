using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.ServerRoles.Services;

/// <summary>Rechte der Dienste im Reiter „Serverrollen“: eins zum Ansehen und eins je Gruppe von Aktionen (ab 0.107.0). Eine neue Aktion muss hier stehen, das prüft ein Test.</summary>
public static class ServiceRights
{
    /// <summary>Terminalserver und Replikation gab es schon vorher, dort gilt das Recht von damals weiter.</summary>
    public static string View(string service) => service switch { "rds" => Permissions.TerminalView, "replica" => Permissions.HyperVViewReplica, _ => $"srv.{service}.view" };

    /// <summary>Trifft zu, sobald man irgendetwas an diesem Dienst ändern darf.</summary>
    public static string AnyChange(string service) => $"{Permissions.Any.Prefix}srv.{service}.manage";

    /// <summary>Recht für Aktionen, die hier noch nicht eingetragen sind. Dieses Recht gibt es nicht, also darf sie niemand, bis sie hier steht.</summary>
    internal const string Unknown = "srv.unknown";

    public static string For(ServerService service, ServiceOp op) => For(service.Key, op.Key, op.Query);

    /// <summary>Abfragen brauchen nur das Recht zum Ansehen, wenn sie nichts auf dem Server auslösen als eine Antwort.</summary>
    private static string For(string service, string op, bool query) => (service, op) switch
    {
        // Wer Exchange betreut, muss deshalb noch nicht sehen, wer wem schreibt.
        ("exchange", "mail.trace" or "queue.mails") => Permissions.SrvExchangeTrace,
        _ when query => View(service),
        (_, "service.start" or "service.stop" or "service.restart") => $"srv.{service}.manage.services",

        ("dhcp", "scope.create" or "scope.edit" or "scope.on" or "scope.off" or "option.set" or "option.edit" or "option.delete") => Permissions.SrvDhcpScopes,
        ("dhcp", "scope.delete") => Permissions.SrvDhcpDelete,
        ("dhcp", "lease.free" or "lease.delete") => Permissions.SrvDhcpLeases,
        ("dhcp", "lease.reserve" or "reservation.create" or "reservation.edit" or "reservation.delete") => Permissions.SrvDhcpReservations,
        ("dhcp", "mac.block" or "filter.add" or "filter.delete") => Permissions.SrvDhcpFilters,
        ("dhcp", "failover.sync" or "backup") => Permissions.SrvDhcpSync,

        ("dns", "record.create" or "record.edit") => Permissions.SrvDnsRecords,
        ("dns", "record.delete") => Permissions.SrvDnsDelete,
        ("dns", "zone.create" or "zone.pause" or "zone.resume" or "zone.aging" or "zone.delete") => Permissions.SrvDnsZones,
        ("dns", "forwarder.add" or "forwarder.delete") => Permissions.SrvDnsForwarders,
        ("dns", "scavenging" or "scavenge" or "cache.clear") => Permissions.SrvDnsCache,

        ("files", "file.close" or "session.close") => Permissions.SrvFilesSessions,
        ("files", "shadow.create") => Permissions.SrvFilesShadows,
        ("files", "shadow.setup") => Permissions.SrvFilesShadowplan,
        ("files", "shadow.delete") => Permissions.SrvFilesShadowdelete,
        ("files", "quota.create" or "quota.edit" or "quota.delete") => Permissions.SrvFilesQuotas,
        ("files", "dfs.create" or "dfs.delete" or "target.add" or "target.on" or "target.off" or "target.delete" or "dfsr.resume" or "dfsr.staging" or "dfsr.poll") => Permissions.SrvFilesDfs,

        ("print", "job.fix" or "job.restart" or "job.pause" or "job.resume" or "job.delete" or "printer.purge" or "spooler.clean") => Permissions.SrvPrintJobs,
        ("print", "printer.pause" or "printer.resume" or "printer.test") => Permissions.SrvPrintPause,
        ("print", "printer.create" or "printer.delete") => Permissions.SrvPrintPrinters,
        ("print", "driver.delete" or "port.create" or "port.delete") => Permissions.SrvPrintDrivers,

        // Wer das bisher durfte, darf es weiter.
        ("rds", "session.logoff") => Permissions.TerminalLogoff,
        ("rds", "session.message") => Permissions.DevicesMessageOne,
        ("rds", "session.disconnect") => Permissions.SrvRdsDisconnect,
        ("rds", "drain.on" or "drain.off") => Permissions.SrvRdsDrain,
        ("rds", "app.create" or "app.edit" or "app.delete") => Permissions.SrvRdsApps,
        ("rds", "limits" or "license") => Permissions.SrvRdsRules,
        ("rds", "profile.delete") => Permissions.SrvRdsProfiles,

        ("mssql", "backup.all" or "db.backup" or "db.check") => Permissions.SrvMssqlBackup,
        ("mssql", "job.start" or "job.stop" or "job.on" or "job.off") => Permissions.SrvMssqlJobs,
        ("mssql", "session.kill") => Permissions.SrvMssqlSessions,
        ("mssql", "db.online" or "db.offline") => Permissions.SrvMssqlOffline,
        ("mssql", "db.shrink" or "setting.set") => Permissions.SrvMssqlSettings,
        ("mssql", "access.grant" or "access.revoke") => Permissions.SrvMssqlAccess,

        ("postgres", "backup.all" or "db.backup") => Permissions.SrvPostgresBackup,
        ("postgres", "db.vacuum") => Permissions.SrvPostgresVacuum,
        ("postgres", "session.cancel" or "session.kill") => Permissions.SrvPostgresSessions,
        ("postgres", "user.on" or "user.off") => Permissions.SrvPostgresUsers,
        ("postgres", "setting.set") => Permissions.SrvPostgresSettings,
        ("postgres", "instance.reload" or "instance.restart") => Permissions.SrvPostgresServices,

        ("mysql", "backup.all" or "db.backup") => Permissions.SrvMysqlBackup,
        ("mysql", "db.optimize") => Permissions.SrvMysqlOptimize,
        ("mysql", "session.cancel" or "session.kill") => Permissions.SrvMysqlSessions,
        ("mysql", "user.on" or "user.off") => Permissions.SrvMysqlUsers,
        ("mysql", "setting.set") => Permissions.SrvMysqlSettings,
        ("mysql", "instance.restart") => Permissions.SrvMysqlServices,

        ("exchange", "queue.retry" or "queue.suspend" or "queue.resume") => Permissions.SrvExchangeQueues,
        ("exchange", "mailbox.quota") => Permissions.SrvExchangeQuotas,
        ("exchange", "db.mount" or "db.dismount") => Permissions.SrvExchangeDatabases,
        ("exchange", "maintenance.on" or "maintenance.off") => Permissions.SrvExchangeMaintenance,

        ("web", "site.start" or "site.stop" or "site.restart") => Permissions.SrvWebSites,
        ("web", "pool.start" or "pool.stop" or "pool.recycle") => Permissions.SrvWebPools,
        ("web", "instance.reload" or "instance.restart") => Permissions.SrvWebServices,

        ("wsus", "update.approve" or "update.decline") => Permissions.SrvWsusApprove,
        ("wsus", "sync.now") => Permissions.SrvWsusSync,
        ("wsus", "computer.move" or "computer.delete" or "group.create" or "group.delete") => Permissions.SrvWsusGroups,
        ("wsus", "sync.plan" or "cleanup") => Permissions.SrvWsusPlan,

        ("ca", "request.issue" or "request.deny") => Permissions.SrvCaRequests,
        ("ca", "cert.revoke" or "cert.unrevoke") => Permissions.SrvCaRevoke,
        ("ca", "template.offer" or "template.remove") => Permissions.SrvCaTemplates,
        ("ca", "crl.publish") => Permissions.SrvCaCrl,

        ("cluster", "role.start" or "role.move") => Permissions.SrvClusterRoles,
        ("cluster", "role.stop") => Permissions.SrvClusterStop,
        ("cluster", "node.drain" or "node.restart" or "node.resume") => Permissions.SrvClusterNodes,
        ("cluster", "role.priority" or "disk.move") => Permissions.SrvClusterSettings,

        ("replica", "replica.test" or "replica.testend") => Permissions.SrvReplicaTest,
        ("replica", "replica.pause" or "replica.resume") => Permissions.SrvReplicaPause,
        ("replica", "failover.planned" or "failover.prepare" or "failover.finish" or "failover.now" or "failover.cancel" or "failover.reverse") => Permissions.SrvReplicaFailover,
        ("replica", "replica.edit" or "replica.remove" or "replica.enable" or "server.accept") => Permissions.SrvReplicaSetup,

        ("vmware", "alarm.ack" or "alarm.reset") => Permissions.SrvVmwareAlarms,
        ("vmware", "vm.start" or "vm.reboot" or "vm.shutdown" or "vm.suspend" or "vm.tools" or "store.refresh") => Permissions.SrvVmwarePower,
        ("vmware", "vm.off" or "vm.reset") => Permissions.SrvVmwareKill,
        ("vmware", "vm.snapshot") => Permissions.SrvVmwareSnapshots,
        ("vmware", "vm.clear" or "vm.consolidate" or "snap.revert" or "snap.delete") => Permissions.SrvVmwareRestore,
        ("vmware", "host.enter" or "host.exit" or "host.restart" or "host.shutdown") => Permissions.SrvVmwareHosts,
        ("vmware", "host.ssh.on" or "host.ssh.off") => Permissions.SrvVmwareSsh,
        _ => Unknown,
    };
}
