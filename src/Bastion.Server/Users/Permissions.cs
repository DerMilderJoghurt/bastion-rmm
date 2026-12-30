namespace Bastion.Server.Users;

/// <summary>
/// Rechte von Bastion. Jedes steht mit Bezeichnung und Stufe in <see cref="PermissionCatalog"/>. Seit der 0.107.0 gibt es für fast jede Aktion ein eigenes Recht. Wer eine Aktion prüft,
/// nimmt immer das genaue Recht. <see cref="Any"/> ist nur für Menüs und Seiten da, die sich zeigen, sobald man dort irgendetwas darf.
/// </summary>
public static class Permissions
{
    /// <summary>Vollzugriff: alle Rechte, auch künftige. Nur für alle Kunden.</summary>
    public const string FullAccess = "*";

    // ---- Geräte ----
    public const string DevicesView = "devices.view.list", DevicesViewUptime = "devices.view.uptime", DevicesViewActivity = "devices.view.activity",
        DevicesViewSearch = "devices.view.search", DevicesViewCompare = "devices.view.compare", DevicesViewFields = "devices.view.fields", DevicesViewUnqueue = "devices.view.unqueue";
    public const string DevicesEditName = "devices.edit.name", DevicesEditNotes = "devices.edit.notes", DevicesEditTags = "devices.edit.tags", DevicesEditFields = "devices.edit.fields",
        DevicesEditLinks = "devices.edit.links", DevicesEditContact = "devices.edit.contact", DevicesEditSite = "devices.edit.site", DevicesEditVm = "devices.edit.vm",
        DevicesEditAdopt = "devices.edit.adopt";
    public const string DevicesConfigureType = "devices.configure.type", DevicesConfigureTimezone = "devices.configure.timezone",
        DevicesConfigureDependency = "devices.configure.dependency", DevicesConfigureOffline = "devices.configure.offline";
    public const string DevicesPowerRestart = "devices.power.restart", DevicesPowerShutdown = "devices.power.shutdown", DevicesPowerSchedule = "devices.power.schedule",
        DevicesPowerWake = "devices.power.wake";
    public const string AgentsLogView = "agents.log.view", AgentsLogDownload = "agents.log.download", AgentsLogVerbose = "agents.log.verbose", AgentsUpdateInstall = "agents.update.install",
        AgentsUpdateRestart = "agents.update.restart", AgentsUpdateSwitch = "agents.update.switch", AgentsUninstall = "agents.uninstall";
    public const string DevicesComputerName = "devices.computername", DevicesRemoveDevice = "devices.remove.device", DevicesRemoveCancel = "devices.remove.cancel", DevicesArchive = "devices.archive", DevicesReplace = "devices.replace";
    public const string DevicesSpeedTestView = "devices.speedtest.view", DevicesSpeedTestRun = "devices.speedtest.run";
    public const string TokensView = "tokens.view.list", TokensViewDownload = "tokens.view.download", TokensViewCreate = "tokens.view.create", TokensRenewRenew = "tokens.renew.renew",
        TokensRenewRevoke = "tokens.renew.revoke";

    // ---- Fernzugriff ----
    public const string RemoteView = "remote.view", RemoteControl = "remote.control", RemoteBackground = "remote.background", RemoteInputLock = "remote.inputlock",
        RemoteScreenshot = "remote.screenshot", RemoteRecord = "remote.record";
    public const string RustDeskConnect = "rustdesk.connect", RustDeskPasswords = "rustdesk.passwords", RustDeskManageInstall = "rustdesk.manage.install",
        RustDeskManageAccess = "rustdesk.manage.access", RustDeskManageAdopt = "rustdesk.manage.adopt";
    public const string RemoteShell = "remote.shell";
    public const string FilesView = "files.view.list", FilesViewDownload = "files.view.download", FilesViewSpace = "files.view.space", FilesEditUpload = "files.edit.upload",
        FilesEditFolders = "files.edit.folders", FilesEditDelete = "files.edit.delete", FilesSession = "files.session";
    public const string VpnDevicePorts = "vpn.device.ports", VpnDeviceTunnel = "vpn.device.tunnel", VpnNetworkTunnel = "vpn.network.tunnel", VpnNetworkScan = "vpn.network.scan", VpnOwnChoose = "vpn.own.choose",
        NetworksEdit = "networks.edit";
    public const string CredentialsView = "credentials.view", CredentialsUse = "credentials.use", CredentialsEdit = "credentials.edit", CredentialsDelete = "credentials.delete";
    public const string RemoteTunnel = "remote.tunnel";

    // ---- Werkzeuge am Gerät ----
    public const string ProcessesView = "processes.view", ProcessesKill = "processes.kill";
    public const string ServicesView = "services.view.services", ServicesControlStart = "services.control.start", ServicesControlStop = "services.control.stop",
        ServicesControlRestart = "services.control.restart", ServicesControlStarttype = "services.control.starttype", ServicesDeleteDelete = "services.delete.delete",
        ServicesDeleteRestore = "services.delete.restore";
    public const string AutostartView = "autostart.view.programs", AutostartManagePrograms = "autostart.manage.programs", AutostartEditPrograms = "autostart.edit.programs";
    public const string AutostartViewTasks = "autostart.view.tasks", AutostartManageTasks = "autostart.manage.tasks", AutostartManageRun = "autostart.manage.run",
        AutostartEditTasks = "autostart.edit.tasks", AutostartEditDelete = "autostart.edit.delete";
    public const string EventsView = "events.view";
    public const string RegistryView = "registry.view.list", RegistryViewExport = "registry.view.export", RegistryEditCreate = "registry.edit.create",
        RegistryEditChange = "registry.edit.change", RegistryEditDelete = "registry.edit.delete";
    public const string FirewallView = "firewall.view", FirewallManageSwitch = "firewall.manage.switch", FirewallManageRules = "firewall.manage.rules",
        FirewallManageDelete = "firewall.manage.delete";
    public const string LocalUsersView = "localusers.view", LocalUsersPasswordReset = "localusers.password.reset", LocalUsersPasswordUnlock = "localusers.password.unlock",
        LocalUsersManageCreate = "localusers.manage.create", LocalUsersManageSwitch = "localusers.manage.switch", LocalUsersManageAdmin = "localusers.manage.admin",
        LocalUsersManageDelete = "localusers.manage.delete";
    public const string ServicesViewProfiles = "services.view.profiles", ProfilesDelete = "profiles.delete";
    public const string ServicesViewShares = "services.view.shares", SharesManageEdit = "shares.manage.edit", SharesManageRights = "shares.manage.rights",
        SharesManageDelete = "shares.manage.delete";
    public const string ServicesViewPrinters = "services.view.printers", PrintersManageQueue = "printers.manage.queue", PrintersManagePause = "printers.manage.pause",
        PrintersManageEdit = "printers.manage.edit", PrintersManageDelete = "printers.manage.delete";
    public const string ServicesViewDefaults = "services.view.defaults", DefaultAppsManage = "defaultapps.manage";
    public const string ServicesViewPower = "services.view.power", PowerManage = "power.manage";

    // ---- Inventar ----
    public const string DevicesInventoryFull = "devices.inventory.full", DevicesInventoryLive = "devices.inventory.live";
    public const string DevicesViewHardware = "devices.view.hardware", DevicesViewAge = "devices.view.age", ServicesViewPeripherals = "services.view.peripherals";
    public const string DevicesViewNetwork = "devices.view.network", DevicesViewTraffic = "devices.view.traffic", ServicesViewPorts = "services.view.ports";
    public const string ServicesViewHardening = "services.view.hardening", ServicesViewAudit = "services.view.audit", ServicesViewKeys = "services.view.keys",
        ServicesViewPrivacy = "services.view.privacy";
    public const string ServicesViewUserdata = "services.view.userdata", ServicesViewCloud = "services.view.cloud", ServicesViewPolicies = "services.view.policies";
    public const string ServicesViewApps = "services.view.apps", ServicesViewOffice = "services.view.office", ServicesViewRemotetools = "services.view.remotetools",
        ServicesViewOther = "services.view.other";
    public const string DevicesViewInventory = "devices.view.inventory", DevicesViewInventorysearch = "devices.view.inventorysearch", DevicesViewExport = "devices.view.export";

    // ---- Sicherheit ----
    public const string ServicesViewAntivirus = "services.view.antivirus", AntivirusScanRun = "antivirus.scan.run", AntivirusScanUpdate = "antivirus.scan.update",
        AntivirusScanClean = "antivirus.scan.clean", AntivirusScanEnable = "antivirus.scan.enable";
    public const string ServicesViewDefender = "services.view.defender", DefenderConfigure = "defender.settings", DefenderManage = "defender.manage",
        DefenderWeakenPause = "defender.weaken.pause", DefenderWeakenRules = "defender.weaken.rules", DefenderWeakenAllow = "defender.weaken.allow";
    public const string BitLockerViewKeys = "bitlocker.view.keys", BitLockerViewList = "bitlocker.view.list", BitLockerManageSuspend = "bitlocker.manage.suspend",
        BitLockerManageEncrypt = "bitlocker.manage.encrypt", BitLockerManageDecrypt = "bitlocker.manage.decrypt", BitLockerManageForget = "bitlocker.manage.forget";
    public const string AdminPasswordsViewCurrent = "adminpasswords.view.current", AdminPasswordsViewArchive = "adminpasswords.view.archive",
        AdminPasswordsRotateChange = "adminpasswords.rotate.change", AdminPasswordsRotateDelete = "adminpasswords.rotate.delete";
    public const string LocalGroupsManageView = "localgroups.manage.view", LocalGroupsManageMembers = "localgroups.manage.members", LocalGroupsManageRules = "localgroups.manage.rules";
    public const string VulnerabilitiesView = "vulnerabilities.view", VulnerabilitiesManageScan = "vulnerabilities.manage.scan", VulnerabilitiesManageHide = "vulnerabilities.manage.hide",
        VulnerabilitiesManageDisplay = "vulnerabilities.manage.display", VulnerabilitiesManageRules = "vulnerabilities.manage.rules";
    public const string ServicesViewCertificates = "services.view.certificates", ServicesViewCertificateslive = "services.view.certificateslive",
        CertificatesManageHide = "certificates.manage.hide", CertificatesManageLimits = "certificates.manage.limits", CertificatesManageDelete = "certificates.manage.delete";

    // ---- Software & Updates ----
    public const string SoftwareView = "software.view.list", SoftwareViewScan = "software.view.scan", SoftwareViewErrors = "software.view.errors",
        SoftwareInstallNew = "software.install.new", SoftwareInstallUpgrade = "software.install.upgrade", SoftwareInstallRepair = "software.install.repair",
        SoftwareInstallSource = "software.install.source", SoftwareInstallManager = "software.install.manager", SoftwareUninstall = "software.uninstall";
    public const string UpdatesView = "updates.view.list", UpdatesViewScan = "updates.view.scan", UpdatesInstallNow = "updates.install.now", UpdatesInstallPlan = "updates.install.plan";
    public const string UpdatesViewRules = "updates.view.rules", PatchingManagePolicies = "patching.manage.policies", PatchingManageCategories = "patching.manage.categories",
        PatchingManageBlocks = "patching.manage.blocks";
    public const string UpdatesViewCatalog = "updates.view.catalog", PatchingManageRefresh = "patching.manage.refresh", PatchingManageConfigs = "patching.manage.configs",
        PatchingManageExceptions = "patching.manage.exceptions";
    public const string UpdatesViewOwn = "updates.view.own", PackagesManageEdit = "packages.manage.edit", PackagesManageTest = "packages.manage.test",
        PackagesManageRelease = "packages.manage.release", PackagesManageDelete = "packages.manage.delete";

    // ---- Serverrollen ----
    public const string RolesView = "roles.view";
    public const string HyperVView = "hyperv.view.vms", HyperVControlStart = "hyperv.control.start", HyperVControlStop = "hyperv.control.stop", HyperVControlKill = "hyperv.control.kill",
        HyperVCheckpointsCreate = "hyperv.checkpoints.create", HyperVCheckpointsRestore = "hyperv.checkpoints.restore", HyperVCheckpointsDelete = "hyperv.checkpoints.delete",
        HyperVConsole = "hyperv.console";
    public const string HyperVViewReplica = "hyperv.view.replica", SrvReplicaTest = "srv.replica.manage.test", SrvReplicaPause = "srv.replica.manage.pause",
        SrvReplicaFailover = "srv.replica.manage.failover", SrvReplicaSetup = "srv.replica.manage.setup", SrvReplicaServices = "srv.replica.manage.services";
    public const string ProxmoxView = "proxmox.view", ProxmoxControlStart = "proxmox.control.start", ProxmoxControlStop = "proxmox.control.stop",
        ProxmoxControlKill = "proxmox.control.kill", ProxmoxSnapshotsCreate = "proxmox.snapshots.create", ProxmoxSnapshotsRestore = "proxmox.snapshots.restore",
        ProxmoxSnapshotsDelete = "proxmox.snapshots.delete", ProxmoxConsole = "proxmox.console";
    public const string SrvVmwareView = "srv.vmware.view", SrvVmwareAlarms = "srv.vmware.manage.alarms", SrvVmwarePower = "srv.vmware.manage.power",
        SrvVmwareKill = "srv.vmware.manage.kill", SrvVmwareSnapshots = "srv.vmware.manage.snapshots", SrvVmwareRestore = "srv.vmware.manage.restore",
        SrvVmwareHosts = "srv.vmware.manage.hosts", SrvVmwareSsh = "srv.vmware.manage.ssh";
    public const string SrvClusterView = "srv.cluster.view", SrvClusterRoles = "srv.cluster.manage.roles", SrvClusterStop = "srv.cluster.manage.stop",
        SrvClusterNodes = "srv.cluster.manage.nodes", SrvClusterSettings = "srv.cluster.manage.settings", SrvClusterServices = "srv.cluster.manage.services";
    public const string DockerView = "docker.view.containers", DockerViewLogs = "docker.view.logs", DockerControlStart = "docker.control.start", DockerControlStop = "docker.control.stop";
    public const string TerminalView = "terminal.view", TerminalLogoff = "terminal.logoff", SrvRdsDisconnect = "srv.rds.manage.disconnect", SrvRdsDrain = "srv.rds.manage.drain",
        SrvRdsApps = "srv.rds.manage.apps", SrvRdsRules = "srv.rds.manage.rules", SrvRdsProfiles = "srv.rds.manage.profiles", SrvRdsServices = "srv.rds.manage.services";
    public const string SrvDhcpView = "srv.dhcp.view", SrvDhcpReservations = "srv.dhcp.manage.reservations", SrvDhcpLeases = "srv.dhcp.manage.leases",
        SrvDhcpScopes = "srv.dhcp.manage.scopes", SrvDhcpDelete = "srv.dhcp.manage.delete", SrvDhcpFilters = "srv.dhcp.manage.filters", SrvDhcpSync = "srv.dhcp.manage.sync",
        SrvDhcpServices = "srv.dhcp.manage.services";
    public const string SrvDnsView = "srv.dns.view", SrvDnsRecords = "srv.dns.manage.records", SrvDnsDelete = "srv.dns.manage.delete", SrvDnsZones = "srv.dns.manage.zones",
        SrvDnsForwarders = "srv.dns.manage.forwarders", SrvDnsCache = "srv.dns.manage.cache", SrvDnsServices = "srv.dns.manage.services";
    public const string SrvFilesView = "srv.files.view", SrvFilesSessions = "srv.files.manage.sessions", SrvFilesShadows = "srv.files.manage.shadows",
        SrvFilesShadowplan = "srv.files.manage.shadowplan", SrvFilesShadowdelete = "srv.files.manage.shadowdelete", SrvFilesQuotas = "srv.files.manage.quotas",
        SrvFilesDfs = "srv.files.manage.dfs", SrvFilesServices = "srv.files.manage.services";
    public const string SrvPrintView = "srv.print.view", SrvPrintJobs = "srv.print.manage.jobs", SrvPrintPause = "srv.print.manage.pause", SrvPrintPrinters = "srv.print.manage.printers",
        SrvPrintDrivers = "srv.print.manage.drivers", SrvPrintServices = "srv.print.manage.services";
    public const string SrvWsusView = "srv.wsus.view", SrvWsusApprove = "srv.wsus.manage.approve", SrvWsusSync = "srv.wsus.manage.sync", SrvWsusGroups = "srv.wsus.manage.groups",
        SrvWsusPlan = "srv.wsus.manage.plan", SrvWsusServices = "srv.wsus.manage.services";
    public const string SrvCaView = "srv.ca.view", SrvCaRequests = "srv.ca.manage.requests", SrvCaRevoke = "srv.ca.manage.revoke", SrvCaTemplates = "srv.ca.manage.templates",
        SrvCaCrl = "srv.ca.manage.crl", SrvCaServices = "srv.ca.manage.services";
    public const string SrvMssqlView = "srv.mssql.view", SrvMssqlBackup = "srv.mssql.manage.backup", SrvMssqlJobs = "srv.mssql.manage.jobs", SrvMssqlSessions = "srv.mssql.manage.sessions",
        SrvMssqlOffline = "srv.mssql.manage.offline", SrvMssqlSettings = "srv.mssql.manage.settings", SrvMssqlAccess = "srv.mssql.manage.access",
        SrvMssqlServices = "srv.mssql.manage.services";
    public const string SrvPostgresView = "srv.postgres.view", SrvPostgresBackup = "srv.postgres.manage.backup", SrvPostgresVacuum = "srv.postgres.manage.vacuum",
        SrvPostgresSessions = "srv.postgres.manage.sessions", SrvPostgresUsers = "srv.postgres.manage.users", SrvPostgresSettings = "srv.postgres.manage.settings",
        SrvPostgresServices = "srv.postgres.manage.services";
    public const string SrvMysqlView = "srv.mysql.view", SrvMysqlBackup = "srv.mysql.manage.backup", SrvMysqlOptimize = "srv.mysql.manage.optimize",
        SrvMysqlSessions = "srv.mysql.manage.sessions", SrvMysqlUsers = "srv.mysql.manage.users", SrvMysqlSettings = "srv.mysql.manage.settings",
        SrvMysqlServices = "srv.mysql.manage.services";
    public const string SrvExchangeView = "srv.exchange.view", SrvExchangeTrace = "srv.exchange.trace", SrvExchangeQueues = "srv.exchange.manage.queues",
        SrvExchangeQuotas = "srv.exchange.manage.quotas", SrvExchangeDatabases = "srv.exchange.manage.databases", SrvExchangeMaintenance = "srv.exchange.manage.maintenance",
        SrvExchangeServices = "srv.exchange.manage.services";
    public const string SrvWebView = "srv.web.view", SrvWebSites = "srv.web.manage.sites", SrvWebPools = "srv.web.manage.pools", SrvWebServices = "srv.web.manage.services";

    // ---- Active Directory ----
    public const string AdView = "ad.view.objects", AdViewBin = "ad.view.bin", AdDeleteObjects = "ad.delete.objects", AdDeleteRestore = "ad.delete.restore";
    public const string AdPasswordUnlock = "ad.password.unlock", AdPasswordReset = "ad.password.reset", AdManageUsers = "ad.manage.users", AdManageSwitch = "ad.manage.switch",
        AdManageLeave = "ad.manage.leave";
    public const string AdManageMembers = "ad.manage.members", AdManageGroups = "ad.manage.groups", AdManageComputers = "ad.manage.computers", AdManageFolders = "ad.manage.folders";
    public const string AdViewReplication = "ad.view.replication", AdManageSync = "ad.manage.sync";
    public const string AdAdminAccounts = "ad.admin.accounts", AdAdminPasswordrules = "ad.admin.passwordrules", AdAdminRoles = "ad.admin.roles", AdAdminBin = "ad.admin.bin";
    public const string AdViewPolicies = "ad.view.policies", AdManagePolicies = "ad.manage.policies";
    public const string EntraView = "entra.view", EntraControlSync = "entra.control.sync", EntraControlSwitch = "entra.control.switch";

    // ---- Backups ----
    public const string ServicesViewBackups = "services.view.backups", ServicesViewBackuppage = "services.view.backuppage", BackupStart = "backup.start", BackupStop = "backup.stop",
        BackupPrune = "backup.prune";
    public const string BackupLogin = "backup.login", BackupExempt = "backup.exempt", BackupWarnings = "backup.warnings";
    public const string ConfigBackupView = "configbackup.view", ConfigBackupCreate = "configbackup.create", ConfigBackupDownload = "configbackup.download",
        ConfigBackupAutomatic = "configbackup.automatic", ConfigBackupRestore = "configbackup.restore", ConfigBackupDelete = "configbackup.delete";

    // ---- Netzwerk ----
    public const string DevicesViewNetdevices = "devices.view.netdevices", DevicesViewNettraffic = "devices.view.nettraffic", DevicesViewSnmp = "devices.view.snmp",
        DevicesViewNetrefresh = "devices.view.netrefresh", DevicesInventorySnmp = "devices.inventory.snmp", DevicesEditNetcreate = "devices.edit.netcreate",
        DevicesEditNetdetails = "devices.edit.netdetails", DevicesEditNetlogin = "devices.edit.netlogin", DevicesEditNetoffline = "devices.edit.netoffline",
        DevicesEditNettrust = "devices.edit.nettrust", DevicesRemoveNetdevice = "devices.remove.netdevice";
    public const string DevicesViewTopology = "devices.view.topology", DevicesViewMap = "devices.view.map";
    public const string RoutersControlRestart = "routers.control.restart", RoutersControlWifi = "routers.control.wifi", RoutersControlHosts = "routers.control.hosts",
        RoutersControlPorts = "routers.control.ports", RoutersControlUpdate = "routers.control.update", RoutersControlBackup = "routers.control.backup";
    public const string DevicesViewMikrotik = "devices.view.mikrotik", MikroTikManageRestart = "mikrotik.manage.restart", MikroTikManageUpdate = "mikrotik.manage.update",
        MikroTikManageFirewall = "mikrotik.manage.firewall", MikroTikManageNetwork = "mikrotik.manage.network", MikroTikManageWifi = "mikrotik.manage.wifi";
    public const string MikroTikCommandRun = "mikrotik.command.run", MikroTikCommandApply = "mikrotik.command.apply", MikroTikCommandTemplates = "mikrotik.command.templates",
        MikroTikCommandScripts = "mikrotik.command.scripts", MikroTikCommandUsers = "mikrotik.command.users", MikroTikCommandAdopt = "mikrotik.command.adopt";
    public const string DevicesViewOpnsense = "devices.view.opnsense", OpnSenseManageGuests = "opnsense.manage.guests", OpnSenseManageApply = "opnsense.manage.apply",
        OpnSenseManageTemplates = "opnsense.manage.templates", OpnSenseManageRules = "opnsense.manage.rules", OpnSenseManageNetwork = "opnsense.manage.network",
        OpnSenseManageVpn = "opnsense.manage.vpn", OpnSenseManageShaper = "opnsense.manage.shaper";

    // ---- Überwachung ----
    public const string ChecksViewAlarms = "checks.view.alarms", ChecksEditAlarms = "checks.edit.alarms", ChecksEditSolutions = "checks.edit.solutions";
    public const string ChecksView = "checks.view.list", ChecksEditRun = "checks.edit.run", ChecksEditSwitch = "checks.edit.switch", ChecksEditChange = "checks.edit.change",
        ChecksEditDelete = "checks.edit.delete";
    public const string ChecksViewPackages = "checks.view.packages", ChecksEditPackages = "checks.edit.packages", ChecksEditPackageswitch = "checks.edit.packageswitch",
        ChecksEditPackagedelete = "checks.edit.packagedelete";
    public const string DevicesViewMaintenance = "devices.view.maintenance", DevicesMaintenanceSwitch = "devices.maintenance.switch", DevicesMaintenanceEdit = "devices.maintenance.edit",
        DevicesMaintenanceDelete = "devices.maintenance.delete", DevicesMaintenanceExempt = "devices.maintenance.exempt";

    // ---- Automation ----
    public const string AssignmentsView = "assignments.view", AssignmentsEditSwitch = "assignments.edit.switch", AssignmentsEditChange = "assignments.edit.change",
        AssignmentsEditDelete = "assignments.edit.delete", AssignmentsEditPilot = "assignments.edit.pilot", AssignmentsEditImport = "assignments.edit.import",
        AssignmentsEditExceptions = "assignments.edit.exceptions";
    public const string AssignmentsEditTemplatelist = "assignments.edit.templatelist", AssignmentsEditTemplates = "assignments.edit.templates";
    public const string JobsView = "jobs.view", JobsRunStart = "jobs.run.start", JobsRunCancel = "jobs.run.cancel", JobsRunConfirm = "jobs.run.confirm", JobsManageEdit = "jobs.manage.edit",
        JobsManageSwitch = "jobs.manage.switch", JobsManageDelete = "jobs.manage.delete", JobsManageRestarts = "jobs.manage.restarts", JobsManageHistory = "jobs.manage.history";
    /// <summary>Fertige Eingriffe in Jobs, Workflows und Vorgaben (ab 0.113.0), je Gruppe eins.</summary>
    public const string BlocksCare = "blocks.care", BlocksSettings = "blocks.settings", BlocksProtect = "blocks.protect", BlocksFiles = "blocks.files", BlocksJoin = "blocks.join", BlocksIsolate = "blocks.isolate";
    public const string BaselinesView = "baselines.view", BaselinesEdit = "baselines.edit";
    public const string CommandsView = "commands.run.view", CommandsRunStart = "commands.run.start", CommandsScript = "commands.script", CommandsManageEdit = "commands.manage.edit",
        CommandsManageShare = "commands.manage.share", CommandsManageDelete = "commands.manage.delete";
    public const string CommunityView = "community.view", CommunityImport = "community.import", CommunityShare = "community.share", CommunityVote = "community.vote", CommunityWish = "community.wish", CommunityAccount = "community.account",
        SettingsCommunityView = "settings.community.view", SettingsCommunity = "settings.community";
    public const string LibraryView = "library.view", LibraryEdit = "library.edit", LibraryDelete = "library.delete", LibraryCategories = "library.categories", LibraryRelease = "library.release",
        LibraryImport = "library.import", LibrarySources = "library.sources", LibraryRun = "library.run", LibrarySnmp = "library.snmp";
    public const string WorkflowsView = "workflows.view", WorkflowsRun = "workflows.run", WorkflowsApprove = "workflows.approve", WorkflowsEdit = "workflows.edit", WorkflowsSwitch = "workflows.switch", WorkflowsDelete = "workflows.delete",
        WorkflowsStop = "workflows.stop", WorkflowsWeb = "workflows.web", WorkflowsHook = "workflows.hook", WorkflowsButton = "workflows.button", WorkflowsMail = "workflows.mail", SettingsAddressView = "settings.address.view", SettingsAddress = "settings.address", SettingsCertificateView = "settings.certificate.view", SettingsCertificate = "settings.certificate", SettingsWorkflowsView = "settings.workflows.view", SettingsWorkflows = "settings.workflows";

    // ---- Kunden & Standorte ----
    public const string CustomersView = "customers.view.list", CustomersViewContacts = "customers.view.contacts", CustomersCreate = "customers.create",
        CustomersEditDetails = "customers.edit.details", CustomersEditCompany = "customers.edit.company", CustomersEditNotes = "customers.edit.notes",
        CustomersEditFields = "customers.edit.fields", CustomersEditContacts = "customers.edit.contacts", CustomersEditRules = "customers.edit.rules",
        CustomersDeleteCustomer = "customers.delete.customer";
    public const string CustomersViewSites = "customers.view.sites", CustomersEditSitecreate = "customers.edit.sitecreate", CustomersEditSites = "customers.edit.sites",
        CustomersEditSitemove = "customers.edit.sitemove", CustomersDeleteSite = "customers.delete.site";
    public const string CustomersSetupArm = "customers.setup.arm", CustomersSetupDisarm = "customers.setup.disarm";
    /// <summary>Verbundene Microsoft 365 je Kunde (ab 0.115.0).</summary>
    public const string M365View = "m365.view", M365Read = "m365.read", M365Connect = "m365.connect", M365Disconnect = "m365.disconnect";
    /// <summary>Etwas in einem Microsoft 365 ändern (ab 0.116.0). Geht nur, wo „Verwalten“ eingeschaltet ist.</summary>
    public const string M365Users = "m365.users", M365Passwords = "m365.passwords", M365Licenses = "m365.licenses", M365Mailboxes = "m365.mailboxes", M365Devices = "m365.devices", M365Templates = "m365.templates", M365Delete = "m365.delete", M365Protect = "m365.protect", M365Trace = "m365.trace";
    public const string DevicesViewReports = "devices.view.reports";

    // ---- Chat & Nachrichten ----
    public const string ChatView = "chat.view", ChatWriteSend = "chat.write.send", ChatWriteTake = "chat.write.take", ChatWriteFiles = "chat.write.files", ChatDelete = "chat.delete";
    public const string DevicesMessageView = "devices.message.view", DevicesMessageOne = "devices.message.one", DevicesMessageMany = "devices.message.many";

    // ---- Einstellungen ----
    public const string SettingsLanguageView = "settings.language.view", SettingsLanguage = "settings.language";
    public const string SettingsBrandingView = "settings.branding.view", SettingsBranding = "settings.branding";
    public const string CustomFieldsManageView = "customfields.manage.view", CustomFieldsManageEdit = "customfields.manage.edit", CustomFieldsManageDelete = "customfields.manage.delete",
        CustomFieldsScripts = "customfields.scripts";
    public const string TagsManageView = "tags.manage.view", TagsManageEdit = "tags.manage.edit", TagsManageDelete = "tags.manage.delete";
    public const string SettingsSigninView = "settings.signin.view", SettingsSignin = "settings.signin";
    /// <summary>KI-Chat in der Oberfläche (ab 0.113.0).</summary>
    public const string AiChat = "ai.chat", AiPromptsShared = "ai.prompts.shared", SettingsAiView = "settings.ai.view", SettingsAi = "settings.ai";
    public const string SettingsSsoView = "settings.sso.view", SettingsSso = "settings.sso";
    public const string SettingsAccessView = "settings.access.view", SettingsAccessBlock = "settings.access.block", SettingsAccess = "settings.access";
    public const string SettingsMonitoringView = "settings.monitoring.view", SettingsMonitoring = "settings.monitoring";
    public const string SettingsSensorsView = "settings.sensors.view", SettingsSensors = "settings.sensors", AgentsReleaseSensorcheck = "agents.release.sensorcheck",
        AgentsReleaseSensors = "agents.release.sensors";
    public const string SettingsVulnerabilitiesView = "settings.vulnerabilities.view", SettingsVulnerabilitiesRefresh = "settings.vulnerabilities.refresh",
        SettingsVulnerabilities = "settings.vulnerabilities";
    public const string SettingsNotificationsView = "settings.notifications.view", SettingsNotificationsTest = "settings.notifications.test",
        SettingsNotifications = "settings.notifications", SettingsNotificationsRules = "settings.notifications.rules", SettingsNotificationsRulesDelete = "settings.notifications.rules.delete",
        SettingsNotificationsLog = "settings.notifications.log", SettingsNotificationsRetry = "settings.notifications.retry";
    public const string SettingsJobsView = "settings.jobs.view", SettingsJobs = "settings.jobs";
    public const string SettingsNetworkView = "settings.network.view", SettingsNetwork = "settings.network";
    public const string SettingsMibsView = "settings.mibs.view", SettingsMibs = "settings.mibs";
    public const string SettingsMapView = "settings.map.view", SettingsMapRefresh = "settings.map.refresh", SettingsMap = "settings.map";
    public const string AgentsReleaseView = "agents.release.view", AgentsReleaseCheck = "agents.release.check", AgentsReleaseTest = "agents.release.test",
        AgentsReleaseAll = "agents.release.all", AgentsReleasePlan = "agents.release.plan", AgentsReleaseWithdraw = "agents.release.withdraw", AgentsReleaseUpload = "agents.release.upload";
    public const string SettingsAgentuiView = "settings.agentui.view", SettingsAgentui = "settings.agentui";
    public const string SettingsInventoryView = "settings.inventory.view", SettingsInventory = "settings.inventory";
    public const string AgentsReleaseSourcesView = "agents.release.sources.view", AgentsReleaseSourcesTest = "agents.release.sources.test", AgentsReleaseSources = "agents.release.sources";
    public const string SettingsPasswordsView = "settings.passwords.view", SettingsPasswords = "settings.passwords";
    public const string SettingsRemoteView = "settings.remote.view", SettingsRemote = "settings.remote";
    public const string SettingsRustdeskView = "settings.rustdesk.view", SettingsRustdesk = "settings.rustdesk";
    public const string SettingsChatView = "settings.chat.view", SettingsChat = "settings.chat";
    public const string SettingsDataView = "settings.data.view", SettingsData = "settings.data";
    public const string SettingsCatalogsView = "settings.catalogs.view", SettingsCatalogsLoad = "settings.catalogs.load", SettingsCatalogs = "settings.catalogs";
    public const string SettingsStorageView = "settings.storage.view", SettingsStorage = "settings.storage";
    public const string AgentsReleaseExtensionsView = "agents.release.extensions.view", AgentsReleaseExtensionsCheck = "agents.release.extensions.check",
        AgentsReleaseExtensions = "agents.release.extensions";

    // ---- Verwaltung ----
    public const string UsersView = "users.view.list", UsersViewLogins = "users.view.logins", UsersManageLoginseen = "users.manage.loginseen",
        UsersManageLogindelete = "users.manage.logindelete", UsersManageReset = "users.manage.reset", UsersManageEdit = "users.manage.edit", UsersManageLock = "users.manage.lock",
        UsersManageDelete = "users.manage.delete";
    public const string UsersViewRoles = "users.view.roles", UsersManageRoles = "users.manage.roles";
    public const string ApiManageKeysView = "api.manage.keys.view", ApiManageKeysRevoke = "api.manage.keys.revoke", ApiManageKeys = "api.manage.keys";
    public const string ApiManageMcpView = "api.manage.mcp.view", ApiManageMcp = "api.manage.mcp", ApiManageMcpManage = "api.manage.mcp.manage";
    public const string AuditView = "audit.view.feed", AuditViewTimes = "audit.view.times", AuditViewExport = "audit.view.export", AuditVerify = "audit.verify", AuditAccept = "audit.accept";
    public const string ErrorsView = "errors.view.list", ErrorsViewDelete = "errors.view.delete";
    public const string SystemMaintainView = "system.maintain.view", SystemMaintainLogs = "system.maintain.logs", SystemMaintainBackup = "system.maintain.backup",
        SystemMaintainCheck = "system.maintain.check", SystemMaintainRestart = "system.maintain.restart", SystemMaintainUpdate = "system.maintain.update",
        SystemMaintainRestore = "system.maintain.restore", SystemMaintainDelete = "system.maintain.delete", SystemMaintainSheet = "system.maintain.sheet",
        SystemMaintainAutomatic = "system.maintain.automatic";

    /// <summary>
    /// Trifft zu, sobald man eines der Rechte hat, die aus einem früheren Recht entstanden sind. Für Menüs, Reiter und Seiten mit mehreren Aktionen.
    /// Die Aktion selbst prüft danach ihr genaues Recht.
    /// </summary>
    public static class Any
    {
        internal const string Prefix = "any:";
        public const string DevicesView = Prefix + "devices.view", DevicesEdit = Prefix + "devices.edit", DevicesRemove = Prefix + "devices.remove",
            DevicesInventory = Prefix + "devices.inventory", DevicesPower = Prefix + "devices.power", DevicesMessage = Prefix + "devices.message",
            DevicesConfigure = Prefix + "devices.configure", DevicesMaintenance = Prefix + "devices.maintenance", AgentsUpdate = Prefix + "agents.update", AgentsLog = Prefix + "agents.log",
            DevicesSpeedTest = Prefix + "devices.speedtest", BitLockerView = Prefix + "bitlocker.view", ConfigBackup = Prefix + "configbackup",
            BitLockerManage = Prefix + "bitlocker.manage", RustDeskManage = Prefix + "rustdesk.manage", FilesView = Prefix + "files.view", FilesEdit = Prefix + "files.edit",
            VpnDevice = Prefix + "vpn.device", VpnNetwork = Prefix + "vpn.network", RoutersControl = Prefix + "routers.control", MikroTikManage = Prefix + "mikrotik.manage",
            MikroTikCommand = Prefix + "mikrotik.command", OpnSenseManage = Prefix + "opnsense.manage", RegistryView = Prefix + "registry.view", RegistryEdit = Prefix + "registry.edit",
            ServicesView = Prefix + "services.view", ServicesControl = Prefix + "services.control", ServicesDelete = Prefix + "services.delete", SharesManage = Prefix + "shares.manage",
            CertificatesManage = Prefix + "certificates.manage", PrintersManage = Prefix + "printers.manage", AntivirusScan = Prefix + "antivirus.scan",
            DefenderWeaken = Prefix + "defender.weaken", AutostartView = Prefix + "autostart.view", AutostartManage = Prefix + "autostart.manage", AutostartEdit = Prefix + "autostart.edit",
            FirewallManage = Prefix + "firewall.manage", VulnerabilitiesManage = Prefix + "vulnerabilities.manage", ChecksView = Prefix + "checks.view", ChecksEdit = Prefix + "checks.edit",
            SoftwareView = Prefix + "software.view", SoftwareInstall = Prefix + "software.install", HyperVView = Prefix + "hyperv.view", HyperVControl = Prefix + "hyperv.control",
            HyperVCheckpoints = Prefix + "hyperv.checkpoints", DockerView = Prefix + "docker.view", DockerControl = Prefix + "docker.control", ProxmoxControl = Prefix + "proxmox.control",
            ProxmoxSnapshots = Prefix + "proxmox.snapshots", LocalUsersPassword = Prefix + "localusers.password", LocalUsersManage = Prefix + "localusers.manage",
            AdView = Prefix + "ad.view", AdPassword = Prefix + "ad.password", AdManage = Prefix + "ad.manage", AdDelete = Prefix + "ad.delete", AdAdmin = Prefix + "ad.admin",
            EntraControl = Prefix + "entra.control", AdminPasswordsView = Prefix + "adminpasswords.view", AdminPasswordsRotate = Prefix + "adminpasswords.rotate",
            LocalGroupsManage = Prefix + "localgroups.manage", ChatWrite = Prefix + "chat.write", UpdatesView = Prefix + "updates.view", UpdatesInstall = Prefix + "updates.install",
            PatchingManage = Prefix + "patching.manage", PackagesManage = Prefix + "packages.manage", CustomersView = Prefix + "customers.view", CustomersEdit = Prefix + "customers.edit",
            CustomersSetup = Prefix + "customers.setup", CustomersDelete = Prefix + "customers.delete", TokensView = Prefix + "tokens.view", TokensRenew = Prefix + "tokens.renew",
            AssignmentsEdit = Prefix + "assignments.edit", JobsRun = Prefix + "jobs.run", JobsManage = Prefix + "jobs.manage", Blocks = Prefix + "blocks", CommandsRun = Prefix + "commands.run",
            CommandsManage = Prefix + "commands.manage", SettingsManage = Prefix + "settings.manage", AgentsRelease = Prefix + "agents.release",
            CustomFieldsManage = Prefix + "customfields.manage", TagsManage = Prefix + "tags.manage", UsersView = Prefix + "users.view", UsersManage = Prefix + "users.manage",
            SystemMaintain = Prefix + "system.maintain", ApiManage = Prefix + "api.manage", ErrorsView = Prefix + "errors.view", AuditView = Prefix + "audit.view",
            SrvDhcp = Prefix + "srv.dhcp.manage", SrvDns = Prefix + "srv.dns.manage", SrvFiles = Prefix + "srv.files.manage", SrvPrint = Prefix + "srv.print.manage",
            SrvRds = Prefix + "srv.rds.manage", SrvMssql = Prefix + "srv.mssql.manage", SrvPostgres = Prefix + "srv.postgres.manage", SrvMysql = Prefix + "srv.mysql.manage",
            SrvExchange = Prefix + "srv.exchange.manage", SrvWeb = Prefix + "srv.web.manage", SrvWsus = Prefix + "srv.wsus.manage", SrvCa = Prefix + "srv.ca.manage",
            SrvCluster = Prefix + "srv.cluster.manage", SrvReplica = Prefix + "srv.replica.manage", SrvVmware = Prefix + "srv.vmware.manage";
    }

    public static IReadOnlyList<PermissionInfo> All => PermissionCatalog.All;

    private static readonly Dictionary<string, PermissionInfo> ByKey = All.ToDictionary(p => p.Key);

    public static PermissionInfo? Find(string key) => ByKey.GetValueOrDefault(key);

    public static bool IsKnown(string key) => key == FullAccess || ByKey.ContainsKey(key);

    /// <summary>Bezeichnung für Meldungen, auch für ein Recht aus der Zeit vor der 0.107.0.</summary>
    public static string LabelOf(string key)
        => key == FullAccess ? "Vollzugriff" : ByKey.TryGetValue(key, out var p) ? p.Name : PermissionHistory.Label(key.StartsWith(Any.Prefix, StringComparison.Ordinal) ? key[Any.Prefix.Length..] : key) ?? key;

    /// <summary>Für gespeicherte Aufträge aus der Zeit vor der 0.107.0: Ein Name von früher trifft zu, sobald man eines der Rechte hat, die daraus entstanden sind.</summary>
    public static string Current(string key) => IsKnown(key) || key.StartsWith(Any.Prefix, StringComparison.Ordinal) || PermissionHistory.Label(key) is null ? key : Any.Prefix + key;

    /// <summary>Ein Recht samt allem, was es einschließt. Ein Name von früher steht für alle Rechte, die daraus entstanden sind.</summary>
    public static IEnumerable<string> Expand(string key)
    {
        if (key == FullAccess) return All.Select(p => p.Key).Prepend(FullAccess);
        var seen = new HashSet<string>();
        var open = new Stack<string>(ByKey.ContainsKey(key) ? [key] : PermissionHistory.Rights(key));
        while (open.TryPop(out var next))
            if (seen.Add(next) && ByKey.TryGetValue(next, out var info))
                foreach (var implied in info.Implies) open.Push(implied);
        return seen;
    }
}
