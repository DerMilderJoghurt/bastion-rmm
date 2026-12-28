using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bastion.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class FinerPermissions : Migration
    {
        /// <summary>
        /// Die Rechte bis zur 0.106.0, was sie einschlossen und was daraus geworden ist. Ein „!“ steht hinter Rechten, die nur für alle Kunden gelten.
        /// Steht hier fest und nicht im Programm, damit die Umstellung auch in Jahren noch dasselbe tut.
        /// </summary>
        private static readonly (string Old, string Implies, string New)[] Map =
        [
            ("devices.view", "", "devices.view.list devices.view.uptime devices.view.activity devices.view.search devices.view.compare devices.view.fields devices.view.unqueue devices.view.hardware devices.view.age devices.view.network devices.view.traffic devices.view.inventory devices.view.inventorysearch devices.view.export devices.view.netdevices devices.view.nettraffic devices.view.snmp devices.view.netrefresh devices.view.topology devices.view.map devices.view.mikrotik devices.view.opnsense devices.view.maintenance devices.view.reports"),
            ("devices.edit", "devices.view", "devices.edit.name devices.edit.notes devices.edit.tags devices.edit.fields devices.edit.links devices.edit.contact devices.edit.site devices.edit.vm devices.edit.adopt devices.edit.netcreate devices.edit.netdetails devices.edit.netlogin devices.edit.netoffline devices.edit.nettrust"),
            ("devices.remove", "devices.view", "devices.remove.device devices.remove.cancel devices.remove.netdevice"),
            ("agents.uninstall", "devices.remove devices.view", "agents.uninstall"),
            ("devices.inventory", "devices.view", "devices.inventory.full devices.inventory.live devices.inventory.snmp"),
            ("devices.power", "devices.view", "devices.power.restart devices.power.shutdown devices.power.schedule devices.power.wake"),
            ("devices.computername", "devices.view", "devices.computername"),
            ("devices.message", "devices.view", "devices.message.view devices.message.one devices.message.many"),
            ("devices.configure", "devices.view", "devices.configure.type devices.configure.timezone devices.configure.dependency devices.configure.offline"),
            ("devices.maintenance", "devices.view", "devices.maintenance.switch devices.maintenance.edit devices.maintenance.delete devices.maintenance.exempt"),
            ("agents.update", "devices.view", "agents.update.install agents.update.restart agents.update.switch"),
            ("agents.log", "devices.view", "agents.log.view agents.log.download agents.log.verbose"),
            ("devices.speedtest", "devices.view", "devices.speedtest.view devices.speedtest.run"),
            ("bitlocker.view", "devices.view", "bitlocker.view.keys bitlocker.view.list"),
            ("configbackup", "devices.view", "configbackup.view configbackup.create configbackup.download configbackup.automatic configbackup.restore configbackup.delete"),
            ("bitlocker.manage", "devices.view", "bitlocker.manage.suspend bitlocker.manage.encrypt bitlocker.manage.decrypt bitlocker.manage.forget"),
            ("remote.view", "devices.view", "remote.view"),
            ("remote.control", "remote.view devices.view", "remote.control"),
            ("rustdesk.connect", "devices.view", "rustdesk.connect"),
            ("rustdesk.manage", "devices.view", "rustdesk.manage.install rustdesk.manage.access rustdesk.manage.adopt"),
            ("rustdesk.passwords", "devices.view", "rustdesk.passwords"),
            ("remote.background", "devices.view", "remote.background"),
            ("remote.shell", "devices.view", "remote.shell"),
            ("files.view", "devices.view", "files.view.list files.view.download files.view.space"),
            ("files.edit", "files.view devices.view", "files.edit.upload files.edit.folders files.edit.delete"),
            ("files.session", "files.view devices.view", "files.session"),
            ("vpn.device", "devices.view", "vpn.device.ports vpn.device.tunnel"),
            ("vpn.network", "devices.view vpn.device", "vpn.network.tunnel vpn.network.scan"),
            ("networks.edit", "devices.view", "networks.edit"),
            ("remote.tunnel", "devices.view", "remote.tunnel"),
            ("routers.control", "devices.view", "routers.control.restart routers.control.wifi routers.control.hosts routers.control.ports routers.control.update routers.control.backup"),
            ("mikrotik.manage", "devices.view", "mikrotik.manage.restart mikrotik.manage.update mikrotik.manage.firewall mikrotik.manage.network mikrotik.manage.wifi"),
            ("mikrotik.command", "mikrotik.manage devices.view", "mikrotik.command.run mikrotik.command.apply mikrotik.command.templates mikrotik.command.scripts mikrotik.command.users mikrotik.command.adopt"),
            ("opnsense.manage", "devices.view", "opnsense.manage.guests opnsense.manage.apply opnsense.manage.templates opnsense.manage.rules opnsense.manage.network opnsense.manage.vpn opnsense.manage.shaper"),
            ("events.view", "devices.view", "events.view"),
            ("registry.view", "devices.view", "registry.view.list registry.view.export"),
            ("registry.edit", "registry.view devices.view", "registry.edit.create registry.edit.change registry.edit.delete"),
            ("processes.view", "devices.view", "processes.view"),
            ("processes.kill", "processes.view devices.view", "processes.kill"),
            ("services.view", "devices.view", "services.view.services services.view.profiles services.view.shares services.view.printers services.view.defaults services.view.power services.view.peripherals services.view.ports services.view.hardening services.view.audit services.view.keys services.view.privacy services.view.userdata services.view.cloud services.view.policies services.view.apps services.view.office services.view.remotetools services.view.other services.view.antivirus services.view.defender services.view.certificates services.view.certificateslive services.view.backups services.view.backuppage"),
            ("services.control", "services.view devices.view", "services.control.start services.control.stop services.control.restart services.control.starttype"),
            ("services.delete", "services.view devices.view", "services.delete.delete services.delete.restore"),
            ("shares.manage", "services.view devices.view", "shares.manage.edit shares.manage.rights shares.manage.delete"),
            ("certificates.manage", "services.view devices.view", "certificates.manage.hide certificates.manage.limits certificates.manage.delete"),
            ("profiles.delete", "services.view devices.view", "profiles.delete"),
            ("printers.manage", "services.view devices.view", "printers.manage.queue printers.manage.pause printers.manage.edit printers.manage.delete"),
            ("backup.start", "services.view devices.view", "backup.start"),
            ("backup.stop", "services.view devices.view", "backup.stop"),
            ("backup.prune", "services.view devices.view", "backup.prune"),
            ("backup.login", "services.view devices.view", "backup.login"),
            ("backup.exempt", "services.view devices.view", "backup.exempt"),
            ("defender.manage", "services.view devices.view", "defender.manage"),
            ("antivirus.scan", "services.view devices.view", "antivirus.scan.run antivirus.scan.update antivirus.scan.clean antivirus.scan.enable"),
            ("defender.settings", "services.view devices.view", "defender.settings"),
            ("defender.weaken", "defender.settings services.view devices.view", "defender.weaken.pause defender.weaken.rules defender.weaken.allow"),
            ("backup.warnings", "services.view devices.view", "backup.warnings"),
            ("defaultapps.manage", "services.view devices.view", "defaultapps.manage"),
            ("power.manage", "services.view devices.view", "power.manage"),
            ("autostart.view", "devices.view", "autostart.view.programs autostart.view.tasks"),
            ("autostart.manage", "autostart.view devices.view", "autostart.manage.programs autostart.manage.tasks autostart.manage.run"),
            ("autostart.edit", "autostart.manage autostart.view devices.view", "autostart.edit.programs autostart.edit.tasks autostart.edit.delete"),
            ("firewall.view", "devices.view", "firewall.view"),
            ("firewall.manage", "firewall.view devices.view", "firewall.manage.switch firewall.manage.rules firewall.manage.delete"),
            ("vulnerabilities.view", "devices.view", "vulnerabilities.view"),
            ("vulnerabilities.manage", "vulnerabilities.view devices.view", "vulnerabilities.manage.scan vulnerabilities.manage.hide vulnerabilities.manage.display vulnerabilities.manage.rules"),
            ("checks.view", "devices.view", "checks.view.alarms checks.view.list checks.view.packages!"),
            ("checks.edit", "checks.view devices.view", "checks.edit.alarms checks.edit.run checks.edit.switch checks.edit.change checks.edit.delete checks.edit.packages! checks.edit.packageswitch! checks.edit.packagedelete!"),
            ("software.view", "devices.view", "software.view.list software.view.scan software.view.errors"),
            ("software.uninstall", "software.view devices.view", "software.uninstall"),
            ("software.install", "software.view devices.view", "software.install.new software.install.upgrade software.install.repair software.install.source software.install.manager"),
            ("roles.view", "devices.view", "roles.view"),
            ("hyperv.view", "devices.view", "hyperv.view.vms hyperv.view.replica"),
            ("hyperv.control", "hyperv.view devices.view", "hyperv.control.start hyperv.control.stop hyperv.control.kill"),
            ("hyperv.checkpoints", "hyperv.view devices.view", "hyperv.checkpoints.create hyperv.checkpoints.restore hyperv.checkpoints.delete"),
            ("hyperv.console", "hyperv.view remote.control remote.view devices.view", "hyperv.console"),
            ("terminal.view", "devices.view", "terminal.view"),
            ("terminal.logoff", "terminal.view devices.view", "terminal.logoff"),
            ("docker.view", "devices.view", "docker.view.containers docker.view.logs"),
            ("docker.control", "docker.view devices.view", "docker.control.start docker.control.stop"),
            ("proxmox.view", "devices.view", "proxmox.view"),
            ("proxmox.control", "proxmox.view devices.view", "proxmox.control.start proxmox.control.stop proxmox.control.kill"),
            ("proxmox.snapshots", "proxmox.view devices.view", "proxmox.snapshots.create proxmox.snapshots.restore proxmox.snapshots.delete"),
            ("proxmox.console", "proxmox.view devices.view", "proxmox.console"),
            ("localusers.view", "devices.view", "localusers.view"),
            ("localusers.password", "localusers.view devices.view", "localusers.password.reset localusers.password.unlock"),
            ("localusers.manage", "localusers.view devices.view", "localusers.manage.create localusers.manage.switch localusers.manage.admin localusers.manage.delete"),
            ("ad.view", "devices.view", "ad.view.objects ad.view.bin ad.view.replication ad.view.policies"),
            ("ad.password", "ad.view devices.view", "ad.password.unlock ad.password.reset"),
            ("ad.manage", "ad.password ad.view devices.view", "ad.manage.users ad.manage.switch ad.manage.leave ad.manage.members ad.manage.groups ad.manage.computers ad.manage.folders ad.manage.sync ad.manage.policies"),
            ("ad.delete", "ad.view devices.view", "ad.delete.objects ad.delete.restore"),
            ("ad.admin", "ad.view devices.view", "ad.admin.accounts ad.admin.passwordrules ad.admin.roles ad.admin.bin"),
            ("entra.view", "devices.view", "entra.view"),
            ("entra.control", "entra.view devices.view", "entra.control.sync entra.control.switch"),
            ("adminpasswords.view", "devices.view", "adminpasswords.view.current adminpasswords.view.archive"),
            ("adminpasswords.rotate", "devices.view", "adminpasswords.rotate.change adminpasswords.rotate.delete"),
            ("localgroups.manage", "localusers.view devices.view", "localgroups.manage.view localgroups.manage.members localgroups.manage.rules"),
            ("chat.view", "devices.view", "chat.view"),
            ("chat.write", "chat.view devices.view", "chat.write.send chat.write.take chat.write.files"),
            ("updates.view", "devices.view", "updates.view.list updates.view.scan updates.view.rules updates.view.catalog updates.view.own"),
            ("updates.install", "updates.view devices.view", "updates.install.now updates.install.plan"),
            ("patching.manage", "updates.view devices.view assignments.view", "patching.manage.policies! patching.manage.categories! patching.manage.blocks! patching.manage.refresh! patching.manage.configs! patching.manage.exceptions!"),
            ("packages.manage", "updates.view devices.view", "packages.manage.edit! packages.manage.test! packages.manage.release! packages.manage.delete!"),
            ("customers.view", "", "customers.view.list customers.view.contacts customers.view.sites"),
            ("customers.edit", "customers.view", "customers.edit.details customers.edit.company customers.edit.notes customers.edit.fields customers.edit.contacts customers.edit.rules customers.edit.sitecreate customers.edit.sites customers.edit.sitemove"),
            ("customers.create", "customers.view", "customers.create!"),
            ("customers.setup", "customers.view", "customers.setup.arm customers.setup.disarm"),
            ("customers.delete", "customers.view", "customers.delete.customer customers.delete.site"),
            ("tokens.view", "customers.view", "tokens.view.list tokens.view.download tokens.view.create"),
            ("tokens.renew", "tokens.view customers.view", "tokens.renew.renew tokens.renew.revoke"),
            ("assignments.view", "", "assignments.view!"),
            ("assignments.edit", "assignments.view", "assignments.edit.switch! assignments.edit.change! assignments.edit.delete! assignments.edit.pilot! assignments.edit.import! assignments.edit.exceptions! assignments.edit.templatelist! assignments.edit.templates!"),
            ("jobs.view", "devices.view", "jobs.view"),
            ("jobs.run", "jobs.view devices.view", "jobs.run.start jobs.run.cancel jobs.run.confirm"),
            ("jobs.manage", "jobs.run jobs.view devices.view", "jobs.manage.edit jobs.manage.switch jobs.manage.delete jobs.manage.restarts"),
            ("commands.run", "devices.view", "commands.run.view commands.run.start"),
            ("commands.script", "commands.run devices.view", "commands.script"),
            ("commands.manage", "commands.run devices.view", "commands.manage.edit! commands.manage.share! commands.manage.delete!"),
            ("settings.manage", "", "settings.language.view! settings.language! settings.branding.view! settings.branding! settings.signin.view! settings.signin! settings.access.view! settings.access.block! settings.access! settings.monitoring.view! settings.monitoring! settings.sensors.view! settings.sensors! settings.vulnerabilities.view! settings.vulnerabilities.refresh! settings.vulnerabilities! settings.notifications.view! settings.notifications.test! settings.notifications! settings.jobs.view! settings.jobs! settings.network.view! settings.network! settings.mibs.view! settings.mibs! settings.map.view! settings.map.refresh! settings.map! settings.agentui.view! settings.agentui! settings.inventory.view! settings.inventory! settings.passwords.view! settings.passwords! settings.remote.view! settings.remote! settings.rustdesk.view! settings.rustdesk! settings.chat.view! settings.chat! settings.data.view! settings.data! settings.catalogs.view! settings.catalogs.load! settings.catalogs! settings.storage.view! settings.storage!"),
            ("agents.release", "", "agents.release.sensorcheck! agents.release.sensors! agents.release.view! agents.release.check! agents.release.test! agents.release.all! agents.release.plan! agents.release.withdraw! agents.release.upload! agents.release.sources.view! agents.release.sources.test! agents.release.sources! agents.release.extensions.view! agents.release.extensions.check! agents.release.extensions!"),
            ("customfields.manage", "", "customfields.manage.view! customfields.manage.edit! customfields.manage.delete!"),
            ("tags.manage", "", "tags.manage.view! tags.manage.edit! tags.manage.delete!"),
            ("customfields.scripts", "customfields.manage", "customfields.scripts!"),
            ("users.view", "", "users.view.list! users.view.logins! users.view.roles!"),
            ("users.manage", "users.view", "users.manage.loginseen! users.manage.logindelete! users.manage.reset! users.manage.edit! users.manage.lock! users.manage.delete! users.manage.roles!"),
            ("system.maintain", "", "system.maintain.view! system.maintain.logs! system.maintain.backup! system.maintain.check! system.maintain.restart! system.maintain.update! system.maintain.restore! system.maintain.delete! system.maintain.sheet!"),
            ("api.manage", "", "api.manage.keys.view! api.manage.keys.revoke! api.manage.keys! api.manage.mcp.view! api.manage.mcp! api.manage.mcp.manage!"),
            ("errors.view", "", "errors.view.list! errors.view.delete!"),
            ("audit.view", "", "audit.view.feed! audit.view.times! audit.view.export!"),
            ("srv.dhcp.view", "devices.view", "srv.dhcp.view"),
            ("srv.dhcp.manage", "srv.dhcp.view devices.view", "srv.dhcp.manage.reservations srv.dhcp.manage.leases srv.dhcp.manage.scopes srv.dhcp.manage.delete srv.dhcp.manage.filters srv.dhcp.manage.sync srv.dhcp.manage.services"),
            ("srv.dns.view", "devices.view", "srv.dns.view"),
            ("srv.dns.manage", "srv.dns.view devices.view", "srv.dns.manage.records srv.dns.manage.delete srv.dns.manage.zones srv.dns.manage.forwarders srv.dns.manage.cache srv.dns.manage.services"),
            ("srv.files.view", "devices.view", "srv.files.view"),
            ("srv.files.manage", "srv.files.view devices.view", "srv.files.manage.sessions srv.files.manage.shadows srv.files.manage.shadowplan srv.files.manage.shadowdelete srv.files.manage.quotas srv.files.manage.dfs srv.files.manage.services"),
            ("srv.print.view", "devices.view", "srv.print.view"),
            ("srv.print.manage", "srv.print.view devices.view", "srv.print.manage.jobs srv.print.manage.pause srv.print.manage.printers srv.print.manage.drivers srv.print.manage.services"),
            ("srv.rds.manage", "terminal.view devices.view", "srv.rds.manage.disconnect srv.rds.manage.drain srv.rds.manage.apps srv.rds.manage.rules srv.rds.manage.profiles srv.rds.manage.services"),
            ("srv.mssql.view", "devices.view", "srv.mssql.view"),
            ("srv.mssql.manage", "srv.mssql.view devices.view", "srv.mssql.manage.backup srv.mssql.manage.jobs srv.mssql.manage.sessions srv.mssql.manage.offline srv.mssql.manage.settings srv.mssql.manage.access srv.mssql.manage.services"),
            ("srv.postgres.view", "devices.view", "srv.postgres.view"),
            ("srv.postgres.manage", "srv.postgres.view devices.view", "srv.postgres.manage.backup srv.postgres.manage.vacuum srv.postgres.manage.sessions srv.postgres.manage.users srv.postgres.manage.settings srv.postgres.manage.services"),
            ("srv.mysql.view", "devices.view", "srv.mysql.view"),
            ("srv.mysql.manage", "srv.mysql.view devices.view", "srv.mysql.manage.backup srv.mysql.manage.optimize srv.mysql.manage.sessions srv.mysql.manage.users srv.mysql.manage.settings srv.mysql.manage.services"),
            ("srv.exchange.view", "devices.view", "srv.exchange.view"),
            ("srv.exchange.manage", "srv.exchange.view devices.view", "srv.exchange.manage.queues srv.exchange.manage.quotas srv.exchange.manage.databases srv.exchange.manage.maintenance srv.exchange.manage.services"),
            ("srv.exchange.trace", "srv.exchange.view devices.view", "srv.exchange.trace"),
            ("srv.web.view", "devices.view", "srv.web.view"),
            ("srv.web.manage", "srv.web.view devices.view", "srv.web.manage.sites srv.web.manage.pools srv.web.manage.services"),
            ("srv.wsus.view", "devices.view", "srv.wsus.view"),
            ("srv.wsus.manage", "srv.wsus.view devices.view", "srv.wsus.manage.approve srv.wsus.manage.sync srv.wsus.manage.groups srv.wsus.manage.plan srv.wsus.manage.services"),
            ("srv.ca.view", "devices.view", "srv.ca.view"),
            ("srv.ca.manage", "srv.ca.view devices.view", "srv.ca.manage.requests srv.ca.manage.revoke srv.ca.manage.templates srv.ca.manage.crl srv.ca.manage.services"),
            ("srv.cluster.view", "devices.view", "srv.cluster.view"),
            ("srv.cluster.manage", "srv.cluster.view devices.view", "srv.cluster.manage.roles srv.cluster.manage.stop srv.cluster.manage.nodes srv.cluster.manage.settings srv.cluster.manage.services"),
            ("srv.replica.manage", "hyperv.view devices.view", "srv.replica.manage.test srv.replica.manage.pause srv.replica.manage.failover srv.replica.manage.setup srv.replica.manage.services"),
            ("srv.vmware.view", "devices.view", "srv.vmware.view"),
            ("srv.vmware.manage", "srv.vmware.view devices.view", "srv.vmware.manage.alarms srv.vmware.manage.power srv.vmware.manage.kill srv.vmware.manage.snapshots srv.vmware.manage.restore srv.vmware.manage.hosts srv.vmware.manage.ssh"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            var own = Map.ToDictionary(m => m.Old, m => m.New.Split(' '));
            // Alles, was ein altes Recht bisher erlaubte, samt dem Eingeschlossenen: So darf danach jeder genau dasselbe wie vorher.
            var pairs = Map.SelectMany(m => m.Implies.Split(' ', StringSplitOptions.RemoveEmptyEntries).Prepend(m.Old).SelectMany(o => own[o]).Distinct()
                .Select(n => $"('{m.Old}', '{n.TrimEnd('!')}', {(n.EndsWith('!') ? "true" : "false")})"));
            migrationBuilder.Sql($"""
                CREATE TEMP TABLE finer_permissions (alt text NOT NULL, neu text NOT NULL, ueberall boolean NOT NULL) ON COMMIT DROP;
                INSERT INTO finer_permissions VALUES {string.Join(", ", pairs)};
                """);
            // Hinweis unter „Rollen & Rechte“, nur wo es wirklich etwas umzustellen gab.
            migrationBuilder.Sql("""
                INSERT INTO settings (key, value)
                SELECT 'permissions.split', '0.107.0' WHERE EXISTS (SELECT 1 FROM permission_grants g JOIN finer_permissions m ON m.alt = g.permission)
                ON CONFLICT (key) DO NOTHING;
                """);
            // Was es nur für alle Kunden gibt, galt an einem einzelnen Kunden schon bisher nicht. Es bleibt dabei.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE finer_grants ON COMMIT DROP AS
                SELECT DISTINCT g.user_id, g.role_id, m.neu AS permission, g.customer_id
                FROM permission_grants g JOIN finer_permissions m ON m.alt = g.permission
                WHERE g.customer_id IS NULL OR NOT m.ueberall;
                DELETE FROM permission_grants WHERE permission IN (SELECT alt FROM finer_permissions);
                INSERT INTO permission_grants (id, user_id, role_id, permission, customer_id)
                SELECT gen_random_uuid(), user_id, role_id, permission, customer_id FROM finer_grants;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Zurück gibt es ein altes Recht nur, wo alles daraus vergeben ist. So darf auch dann niemand mehr als vorher.
            migrationBuilder.Sql($"""
                CREATE TEMP TABLE finer_permissions (alt text NOT NULL, neu text NOT NULL, ueberall boolean NOT NULL) ON COMMIT DROP;
                INSERT INTO finer_permissions VALUES {string.Join(", ", Map.SelectMany(m => m.New.Split(' ').Select(n => $"('{m.Old}', '{n.TrimEnd('!')}', {(n.EndsWith('!') ? "true" : "false")})")))};
                CREATE TEMP TABLE finer_grants ON COMMIT DROP AS
                SELECT g.user_id, g.role_id, m.alt AS permission, g.customer_id
                FROM permission_grants g JOIN finer_permissions m ON m.neu = g.permission
                GROUP BY g.user_id, g.role_id, m.alt, g.customer_id
                HAVING count(DISTINCT m.neu) = (SELECT count(*) FROM finer_permissions a WHERE a.alt = m.alt AND (g.customer_id IS NULL OR NOT a.ueberall));
                DELETE FROM permission_grants WHERE permission IN (SELECT neu FROM finer_permissions);
                INSERT INTO permission_grants (id, user_id, role_id, permission, customer_id)
                SELECT gen_random_uuid(), user_id, role_id, permission, customer_id FROM finer_grants;
                DELETE FROM settings WHERE key = 'permissions.split';
                """);
        }
    }
}
