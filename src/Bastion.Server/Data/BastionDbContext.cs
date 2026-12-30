using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Data;

public sealed class BastionDbContext(DbContextOptions<BastionDbContext> options)
    : DbContext(options), IDataProtectionKeyContext
{
    /// <summary>Was seit dem letzten Protokolleintrag gespeichert wurde, für vorher und nachher im Activity Feed.</summary>
    internal List<(Guid? Owner, Bastion.Server.Users.AuditChange Change)> Changed { get; } = [];

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        var changed = Bastion.Server.Users.AuditChanges.Collect(ChangeTracker);
        var count = base.SaveChanges(acceptAllChangesOnSuccess);
        Changed.AddRange(changed);
        return count;
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var changed = Bastion.Server.Users.AuditChanges.Collect(ChangeTracker);
        var tags = Bastion.Server.Customers.TagStore.Collect(ChangeTracker);
        var count = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        // Ein Tag bleibt bekannt, auch wenn es später niemand mehr hat.
        await Bastion.Server.Customers.TagStore.RememberAsync(this, tags, cancellationToken);
        Changed.AddRange(changed);
        return count;
    }

    public DbSet<AgentEntity> Agents => Set<AgentEntity>();
    public DbSet<NetworkDeviceEntity> NetworkDevices => Set<NetworkDeviceEntity>();
    public DbSet<AgentPortsEntity> AgentPorts => Set<AgentPortsEntity>();
    public DbSet<AgentTrafficEntity> AgentTraffic => Set<AgentTrafficEntity>();
    public DbSet<NetworkDeviceSampleEntity> NetworkDeviceSamples => Set<NetworkDeviceSampleEntity>();
    public DbSet<CustomerEntity> Customers => Set<CustomerEntity>();
    public DbSet<SiteEntity> Sites => Set<SiteEntity>();
    public DbSet<CustomerContactEntity> CustomerContacts => Set<CustomerContactEntity>();
    public DbSet<CustomerLinkEntity> CustomerLinks => Set<CustomerLinkEntity>();
    public DbSet<DeviceLinkEntity> DeviceLinks => Set<DeviceLinkEntity>();
    public DbSet<ExtraNetworkEntity> ExtraNetworks => Set<ExtraNetworkEntity>();
    public DbSet<CustomerLogoEntity> CustomerLogos => Set<CustomerLogoEntity>();
    public DbSet<BrandingImageEntity> BrandingImages => Set<BrandingImageEntity>();
    public DbSet<ServerKeyEntity> ServerKeys => Set<ServerKeyEntity>();
    public DbSet<AvailabilityEntity> Availability => Set<AvailabilityEntity>();
    public DbSet<MaintenancePeriodEntity> MaintenancePeriods => Set<MaintenancePeriodEntity>();
    public DbSet<MaintenanceWindowEntity> MaintenanceWindows => Set<MaintenanceWindowEntity>();
    public DbSet<MaintenanceWindowDeviceEntity> MaintenanceWindowDevices => Set<MaintenanceWindowDeviceEntity>();
    public DbSet<UserEntity> Users => Set<UserEntity>();
    public DbSet<RoleEntity> Roles => Set<RoleEntity>();
    public DbSet<BitLockerKeyEntity> BitLockerKeys => Set<BitLockerKeyEntity>();
    public DbSet<BitLockerArchiveEntity> BitLockerArchive => Set<BitLockerArchiveEntity>();
    public DbSet<ConfigBackupEntity> ConfigBackups => Set<ConfigBackupEntity>();
    public DbSet<VmwareEntity> Vmwares => Set<VmwareEntity>();
    public DbSet<MikroTikEntity> MikroTiks => Set<MikroTikEntity>();
    public DbSet<MikroTikBackupEntity> MikroTikBackups => Set<MikroTikBackupEntity>();
    public DbSet<MikroTikTemplateEntity> MikroTikTemplates => Set<MikroTikTemplateEntity>();
    public DbSet<MikroTikRunEntity> MikroTikRuns => Set<MikroTikRunEntity>();
    public DbSet<MikroTikFlowEntity> MikroTikFlows => Set<MikroTikFlowEntity>();
    public DbSet<FirewallEntity> Firewalls => Set<FirewallEntity>();
    public DbSet<FirewallTemplateEntity> FirewallTemplates => Set<FirewallTemplateEntity>();
    public DbSet<FirewallRunEntity> FirewallRuns => Set<FirewallRunEntity>();
    public DbSet<FirewallFlowEntity> FirewallFlows => Set<FirewallFlowEntity>();
    public DbSet<RustDeskDeviceEntity> RustDeskDevices => Set<RustDeskDeviceEntity>();
    public DbSet<UpdateEventEntity> UpdateEvents => Set<UpdateEventEntity>();
    public DbSet<PatchCategoryEntity> PatchCategories => Set<PatchCategoryEntity>();
    public DbSet<PatchPolicyEntity> PatchPolicies => Set<PatchPolicyEntity>();
    public DbSet<PatchBlockEntity> PatchBlocks => Set<PatchBlockEntity>();
    public DbSet<PatchPlanEntity> PatchPlans => Set<PatchPlanEntity>();
    public DbSet<PatchRunEntity> PatchRuns => Set<PatchRunEntity>();
    public DbSet<PatchItemEntity> PatchItems => Set<PatchItemEntity>();
    public DbSet<PackageConfigEntity> PackageConfigs => Set<PackageConfigEntity>();
    public DbSet<SoftwareSetEntity> SoftwareSets => Set<SoftwareSetEntity>();
    public DbSet<CredentialEntity> Credentials => Set<CredentialEntity>();
    public DbSet<CredentialHideEntity> CredentialHides => Set<CredentialHideEntity>();
    public DbSet<CredentialUseEntity> CredentialUses => Set<CredentialUseEntity>();
    public DbSet<SshHostKeyEntity> SshHostKeys => Set<SshHostKeyEntity>();
    public DbSet<PackageExceptionEntity> PackageExceptions => Set<PackageExceptionEntity>();
    public DbSet<PackagePassEntity> PackagePasses => Set<PackagePassEntity>();
    public DbSet<PackageJobEntity> PackageJobs => Set<PackageJobEntity>();
    public DbSet<PackageFeedEntity> PackageFeeds => Set<PackageFeedEntity>();
    public DbSet<PackageCatalogEntity> PackageCatalog => Set<PackageCatalogEntity>();
    public DbSet<JobEntity> Jobs => Set<JobEntity>();
    public DbSet<JobRunEntity> JobRuns => Set<JobRunEntity>();
    public DbSet<BlockFileEntity> BlockFiles => Set<BlockFileEntity>();
    public DbSet<BaselineEntity> Baselines => Set<BaselineEntity>();
    public DbSet<BaselineStateEntity> BaselineStates => Set<BaselineStateEntity>();
    public DbSet<TelegramLinkEntity> TelegramLinks => Set<TelegramLinkEntity>();
    public DbSet<TelegramAskEntity> TelegramAsks => Set<TelegramAskEntity>();
    public DbSet<JobAlarmEntity> JobAlarms => Set<JobAlarmEntity>();
    public DbSet<OwnPackageEntity> OwnPackages => Set<OwnPackageEntity>();
    public DbSet<OwnVersionEntity> OwnVersions => Set<OwnVersionEntity>();
    public DbSet<OwnVersionFileEntity> OwnVersionFiles => Set<OwnVersionFileEntity>();
    public DbSet<OwnFileEntity> OwnFiles => Set<OwnFileEntity>();
    public DbSet<OwnStoreEntity> OwnStores => Set<OwnStoreEntity>();
    public DbSet<BackupStoreEntity> BackupStores => Set<BackupStoreEntity>();
    public DbSet<BackupCopyEntity> BackupCopies => Set<BackupCopyEntity>();
    public DbSet<OwnInstallEntity> OwnInstalls => Set<OwnInstallEntity>();
    public DbSet<DeviceChangeEntity> DeviceChanges => Set<DeviceChangeEntity>();
    public DbSet<AgentLogEntity> AgentLogs => Set<AgentLogEntity>();
    public DbSet<CheckEntity> Checks => Set<CheckEntity>();
    public DbSet<CheckPackageEntity> CheckPackages => Set<CheckPackageEntity>();
    public DbSet<TemplateEntity> Templates => Set<TemplateEntity>();
    public DbSet<CheckOverrideEntity> CheckOverrides => Set<CheckOverrideEntity>();
    public DbSet<CheckMemoryEntity> CheckMemories => Set<CheckMemoryEntity>();
    public DbSet<CheckStateEntity> CheckStates => Set<CheckStateEntity>();
    public DbSet<CheckAlarmEntity> CheckAlarms => Set<CheckAlarmEntity>();
    public DbSet<AlarmSolutionEntity> AlarmSolutions => Set<AlarmSolutionEntity>();
    public DbSet<CheckResultEntity> CheckResults => Set<CheckResultEntity>();
    public DbSet<SensorPackageEntity> SensorPackages => Set<SensorPackageEntity>();
    public DbSet<DeviceSensorEntity> DeviceSensors => Set<DeviceSensorEntity>();
    public DbSet<ToolReleaseEntity> ToolReleases => Set<ToolReleaseEntity>();
    public DbSet<DeviceToolEntity> DeviceTools => Set<DeviceToolEntity>();
    public DbSet<SpeedTestEntity> SpeedTests => Set<SpeedTestEntity>();
    public DbSet<AiCommandEntity> AiCommands => Set<AiCommandEntity>();
    public DbSet<AiCommandRunEntity> AiCommandRuns => Set<AiCommandRunEntity>();
    public DbSet<ScriptEntity> Scripts => Set<ScriptEntity>();
    public DbSet<ScriptVersionEntity> ScriptVersions => Set<ScriptVersionEntity>();
    public DbSet<ScriptCategoryEntity> ScriptCategories => Set<ScriptCategoryEntity>();
    public DbSet<CommunitySourceEntity> CommunitySources => Set<CommunitySourceEntity>();
    public DbSet<CommunityImportEntity> CommunityImports => Set<CommunityImportEntity>();
    public DbSet<CommunityShareEntity> CommunityShares => Set<CommunityShareEntity>();
    public DbSet<CommunityVoteEntity> CommunityVotes => Set<CommunityVoteEntity>();
    public DbSet<CommunityTalkEntity> CommunityTalks => Set<CommunityTalkEntity>();
    public DbSet<CommunityReadEntity> CommunityReads => Set<CommunityReadEntity>();
    public DbSet<GitHubAccountEntity> GitHubAccounts => Set<GitHubAccountEntity>();
    public DbSet<ScriptSourceEntity> ScriptSources => Set<ScriptSourceEntity>();
    public DbSet<ScriptRunEntity> ScriptRuns => Set<ScriptRunEntity>();
    public DbSet<ScriptBatchEntity> ScriptBatches => Set<ScriptBatchEntity>();
    public DbSet<ScriptBatchDeviceEntity> ScriptBatchDevices => Set<ScriptBatchDeviceEntity>();
    public DbSet<SnmpTemplateEntity> SnmpTemplates => Set<SnmpTemplateEntity>();
    public DbSet<ConditionHoldEntity> ConditionHolds => Set<ConditionHoldEntity>();
    public DbSet<ConditionValueEntity> ConditionValues => Set<ConditionValueEntity>();
    public DbSet<WorkflowEntity> Workflows => Set<WorkflowEntity>();
    public DbSet<WorkflowVersionEntity> WorkflowVersions => Set<WorkflowVersionEntity>();
    public DbSet<WorkflowRunEntity> WorkflowRuns => Set<WorkflowRunEntity>();
    public DbSet<WorkflowMarkEntity> WorkflowMarks => Set<WorkflowMarkEntity>();
    public DbSet<WorkflowRecordEntity> WorkflowRecords => Set<WorkflowRecordEntity>();
    public DbSet<WorkflowNoticeEntity> WorkflowNotices => Set<WorkflowNoticeEntity>();
    public DbSet<WorkflowDigestEntity> WorkflowDigests => Set<WorkflowDigestEntity>();
    public DbSet<NotifyRuleEntity> NotifyRules => Set<NotifyRuleEntity>();
    public DbSet<NotifyDeliveryEntity> NotifyDeliveries => Set<NotifyDeliveryEntity>();
    public DbSet<NotifyMarkEntity> NotifyMarks => Set<NotifyMarkEntity>();
    public DbSet<InstallFailureEntity> InstallFailures => Set<InstallFailureEntity>();
    public DbSet<FavoriteEntity> Favorites => Set<FavoriteEntity>();
    public DbSet<VmLinkEntity> VmLinks => Set<VmLinkEntity>();
    public DbSet<VmBackupExemptEntity> VmBackupExempts => Set<VmBackupExemptEntity>();
    public DbSet<QueuedActionEntity> QueuedActions => Set<QueuedActionEntity>();
    public DbSet<PackageTakeoverEntity> PackageTakeovers => Set<PackageTakeoverEntity>();
    public DbSet<PackageMappingEntity> PackageMappings => Set<PackageMappingEntity>();
    public DbSet<M365TenantEntity> M365Tenants => Set<M365TenantEntity>();
    public DbSet<M365AreaEntity> M365Areas => Set<M365AreaEntity>();
    public DbSet<M365RunEntity> M365Runs => Set<M365RunEntity>();
    public DbSet<M365TemplateEntity> M365Templates => Set<M365TemplateEntity>();
    public DbSet<AgentSnapshotEntity> AgentSnapshots => Set<AgentSnapshotEntity>();
    public DbSet<PermissionGrantEntity> PermissionGrants => Set<PermissionGrantEntity>();
    public DbSet<PasskeyEntity> Passkeys => Set<PasskeyEntity>();
    public DbSet<AuditEntity> AuditLog => Set<AuditEntity>();
    public DbSet<AuditChainEntity> AuditChain => Set<AuditChainEntity>();
    public DbSet<PasswordResetEntity> PasswordResets => Set<PasswordResetEntity>();
    public DbSet<LoginProviderEntity> LoginProviders => Set<LoginProviderEntity>();
    public DbSet<LoginLinkEntity> LoginLinks => Set<LoginLinkEntity>();
    public DbSet<AiProviderEntity> AiProviders => Set<AiProviderEntity>();
    public DbSet<AiChatEntity> AiChats => Set<AiChatEntity>();
    public DbSet<AiMessageEntity> AiMessages => Set<AiMessageEntity>();
    public DbSet<AiFileEntity> AiFiles => Set<AiFileEntity>();
    public DbSet<AiPromptEntity> AiPrompts => Set<AiPromptEntity>();
    public DbSet<AiUsageEntity> AiUsage => Set<AiUsageEntity>();
    public DbSet<AiScheduleEntity> AiSchedules => Set<AiScheduleEntity>();
    public DbSet<RemovedAgentEntity> RemovedAgents => Set<RemovedAgentEntity>();
    public DbSet<Errors.ServerErrorEntity> ServerErrors => Set<Errors.ServerErrorEntity>();
    public DbSet<IpBlockEntity> IpBlocks => Set<IpBlockEntity>();
    public DbSet<LoginAttemptEntity> LoginAttempts => Set<LoginAttemptEntity>();
    public DbSet<ApiKeyEntity> ApiKeys => Set<ApiKeyEntity>();
    public DbSet<McpClientEntity> McpClients => Set<McpClientEntity>();
    public DbSet<McpConnectionEntity> McpConnections => Set<McpConnectionEntity>();
    public DbSet<McpTokenEntity> McpTokens => Set<McpTokenEntity>();
    public DbSet<WorkTimeEntity> WorkTimes => Set<WorkTimeEntity>();
    public DbSet<InstallTokenEntity> InstallTokens => Set<InstallTokenEntity>();
    public DbSet<AssignmentRuleEntity> AssignmentRules => Set<AssignmentRuleEntity>();
    public DbSet<UserComputerEntity> UserComputers => Set<UserComputerEntity>();
    public DbSet<UserConnectEntity> UserConnects => Set<UserConnectEntity>();
    public DbSet<AgentReleaseEntity> AgentReleases => Set<AgentReleaseEntity>();
    public DbSet<TagEntity> Tags => Set<TagEntity>();
    public DbSet<SettingEntity> Settings => Set<SettingEntity>();
    public DbSet<MibEntity> Mibs => Set<MibEntity>();
    public DbSet<SnmpWalkEntity> SnmpWalks => Set<SnmpWalkEntity>();
    public DbSet<ToolHashEntity> ToolHashes => Set<ToolHashEntity>();
    public DbSet<GeoPinEntity> GeoPins => Set<GeoPinEntity>();
    public DbSet<CustomFieldEntity> CustomFields => Set<CustomFieldEntity>();
    public DbSet<CustomFieldCategoryEntity> CustomFieldCategories => Set<CustomFieldCategoryEntity>();
    public DbSet<CustomFieldValueEntity> CustomFieldValues => Set<CustomFieldValueEntity>();
    public DbSet<CustomFieldChangeEntity> CustomFieldChanges => Set<CustomFieldChangeEntity>();
    public DbSet<CustomFieldRunEntity> CustomFieldRuns => Set<CustomFieldRunEntity>();

    public DbSet<AssignmentVersionEntity> AssignmentVersions => Set<AssignmentVersionEntity>();
    public DbSet<Assignments.ScopeRuleEntity> ScopeRules => Set<Assignments.ScopeRuleEntity>();
    public DbSet<AdminAccountEntity> AdminAccounts => Set<AdminAccountEntity>();
    public DbSet<DefenderStateEntity> DefenderStates => Set<DefenderStateEntity>();
    public DbSet<LocalGroupStateEntity> LocalGroupStates => Set<LocalGroupStateEntity>();
    public DbSet<AdminPasswordEntity> AdminPasswords => Set<AdminPasswordEntity>();
    public DbSet<AdminPasswordViewEntity> AdminPasswordViews => Set<AdminPasswordViewEntity>();
    public DbSet<ChatEntity> Chats => Set<ChatEntity>();
    public DbSet<NoticeEntity> Notices => Set<NoticeEntity>();
    public DbSet<NoticeRecipientEntity> NoticeRecipients => Set<NoticeRecipientEntity>();
    public DbSet<ChatMessageEntity> ChatMessages => Set<ChatMessageEntity>();
    public DbSet<VulnCveEntity> VulnCves => Set<VulnCveEntity>();
    public DbSet<VulnRangeEntity> VulnRanges => Set<VulnRangeEntity>();
    public DbSet<VulnFeedEntity> VulnFeeds => Set<VulnFeedEntity>();
    public DbSet<VulnExploitedEntity> VulnExploited => Set<VulnExploitedEntity>();
    public DbSet<VulnEpssEntity> VulnEpss => Set<VulnEpssEntity>();
    public DbSet<VulnEuvdEntity> VulnEuvd => Set<VulnEuvdEntity>();
    public DbSet<VulnProgramEntity> VulnPrograms => Set<VulnProgramEntity>();
    public DbSet<VulnFindingEntity> VulnFindings => Set<VulnFindingEntity>();
    public DbSet<VulnScanEntity> VulnScans => Set<VulnScanEntity>();
    public DbSet<VulnHiddenEntity> VulnHidden => Set<VulnHiddenEntity>();
    public DbSet<HiddenCertificateEntity> HiddenCertificates => Set<HiddenCertificateEntity>();
    public DbSet<VulnHistoryEntity> VulnHistory => Set<VulnHistoryEntity>();
    public DbSet<VulnFixEntity> VulnFixes => Set<VulnFixEntity>();

    /// <summary>Schlüssel für Login-Cookies, damit Sitzungen einen Container-Neustart überleben.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserComputerEntity>(e =>
        {
            e.ToTable("user_computers");
            e.HasKey(x => new { x.UserId, x.AgentId });
            e.Property(x => x.Account).HasMaxLength(256);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Agent).WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<UserConnectEntity>(e =>
        {
            e.ToTable("user_connects");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(UserConnectEntity.MaxName);
            e.Property(x => x.System).HasMaxLength(16);
            e.Property(x => x.Version).HasMaxLength(UserConnectEntity.MaxVersion);
            e.HasIndex(x => new { x.UserId, x.KeyHash }).IsUnique();
            e.HasIndex(x => x.SetupId).IsUnique();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MibEntity>(e =>
        {
            e.ToTable("mibs");
            e.HasKey(x => x.Module);
            e.Property(x => x.Module).HasMaxLength(128);
            e.Property(x => x.Category).HasMaxLength(60);
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.UploadedBy).HasMaxLength(100);
        });
        modelBuilder.Entity<SnmpWalkEntity>(e =>
        {
            e.ToTable("snmp_walks");
            e.HasKey(x => x.DeviceId);
            e.Property(x => x.By).HasMaxLength(100);
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasOne<NetworkDeviceEntity>().WithOne().HasForeignKey<SnmpWalkEntity>(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ToolHashEntity>(e =>
        {
            e.ToTable("tool_hashes");
            e.HasKey(x => new { x.ToolId, x.Hash });
            e.Property(x => x.ToolId).HasMaxLength(64);
            e.Property(x => x.Hash).HasMaxLength(64);
        });
        modelBuilder.Entity<GeoPinEntity>(e =>
        {
            e.ToTable("geo_pins");
            e.HasKey(x => new { x.Scope, x.TargetId });
            e.Property(x => x.Scope).HasMaxLength(10);
            e.Property(x => x.Place).HasMaxLength(100);
            e.Property(x => x.Country).HasMaxLength(2);
            e.Property(x => x.By).HasMaxLength(100);
        });
        modelBuilder.Entity<SettingEntity>(e =>
        {
            e.ToTable("settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
        });
        modelBuilder.Entity<AgentEntity>(e =>
        {
            e.ToTable("agents");
            e.HasKey(x => x.Id);
            e.Property(x => x.SecretHash).IsRequired();
            e.Property(x => x.Hostname).HasMaxLength(255);
            e.Property(x => x.SystemHostname).HasMaxLength(255);
            e.Property(x => x.OsPlatform).HasMaxLength(32);
            e.Property(x => x.OsDescription).HasMaxLength(255);
            e.Property(x => x.OsVersion).HasMaxLength(64);
            e.Property(x => x.Architecture).HasMaxLength(32);
            e.Property(x => x.CpuModel).HasMaxLength(255);
            e.Property(x => x.AgentVersion).HasMaxLength(64);
            e.Property(x => x.LastRemoteIp).HasMaxLength(64);
            e.Property(x => x.ServerHost).HasMaxLength(300);
            e.Property(x => x.PublicIp).HasMaxLength(45);
            e.Property(x => x.Manufacturer).HasMaxLength(128);
            e.Property(x => x.Model).HasMaxLength(128);
            e.Property(x => x.SerialNumber).HasMaxLength(128);
            e.Property(x => x.Virtualization).HasMaxLength(16);
            e.Property(x => x.Domain).HasMaxLength(128);
            e.Property(x => x.DeviceType).HasMaxLength(32);
            e.Property(x => x.LastUser).HasMaxLength(255);
            e.Property(x => x.OsBuild).HasMaxLength(64);
            e.Property(x => x.OsDisplayVersion).HasMaxLength(64);
            e.Property(x => x.TimeZone).HasMaxLength(128);
            e.Property(x => x.DrivesJson).HasColumnType("jsonb");
            e.Property(x => x.NetworkJson).HasColumnType("jsonb");
            e.Property(x => x.HealthJson).HasColumnType("jsonb");
            e.Property(x => x.BitLockerIssueJson).HasColumnType("jsonb");
            e.Property(x => x.InventorySumsJson).HasColumnType("jsonb");
            e.Property(x => x.InventoryErrorsJson).HasColumnType("jsonb");
            e.Property(x => x.SessionsJson).HasColumnType("jsonb");
            e.Property(x => x.AgentUpdateJson).HasColumnType("jsonb");
            e.Property(x => x.GuardJson).HasColumnType("jsonb");
            e.Property(x => x.UninstallFailureJson).HasColumnType("jsonb");
            e.Property(x => x.OldAgentVersion).HasMaxLength(64);
            e.Property(x => x.BackupExempt).HasMaxLength(300);
            e.Property(x => x.BackupExemptBy).HasMaxLength(255);
            e.Property(x => x.AgentSwitch).HasMaxLength(8);
            e.Property(x => x.ShutdownKind).HasMaxLength(16);
            e.Property(x => x.LogPosition).HasMaxLength(64);
            e.Property(x => x.SoftwareJson).HasColumnType("jsonb");
            e.Property(x => x.ServicesJson).HasColumnType("jsonb");
            e.Property(x => x.UsersJson).HasColumnType("jsonb");
            e.Property(x => x.HardwareJson).HasColumnType("jsonb");
            e.Property(x => x.LiveSectionsJson).HasMaxLength(1000);
            e.Property(x => x.RolesJson).HasColumnType("jsonb");
            e.Property(x => x.AdOu).HasMaxLength(500);
            e.HasOne(x => x.ContactUser).WithMany().HasForeignKey(x => x.ContactUserId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.DeviceTypeOverride).HasMaxLength(32);
            e.Property(x => x.MaintenanceNote).HasMaxLength(500);
            e.Property(x => x.MaintenanceBy).HasMaxLength(255);
            e.Property(x => x.ScheduledRestartBy).HasMaxLength(255);
            e.Property(x => x.ScheduledRestartMessage).HasMaxLength(500);
            e.Ignore(x => x.EffectiveDeviceType);
            e.HasIndex(x => x.ScheduledRestartUtc);
            e.Property(x => x.AgentInterfaceJson).HasMaxLength(1000);
            e.Property(x => x.RemoteRuleJson).HasMaxLength(2000);
            e.Property(x => x.Notes).HasMaxLength(8000);
            e.HasIndex(x => x.Tags).HasMethod("gin");
            // Archiviertes kommt in keiner Abfrage vor, außer sie verlangt es mit IgnoreQueryFilters.
            e.HasQueryFilter(x => x.ArchivedUtc == null);
            e.Property(x => x.ArchivedBy).HasMaxLength(255);
            e.Property(x => x.ArchivedNote).HasMaxLength(300);
            e.HasIndex(x => x.Hostname);
            e.HasIndex(x => x.SiteId);
            // Standort mit Geräten lässt sich nicht löschen, die Geräte müssen erst umziehen.
            e.HasOne(x => x.Site).WithMany(s => s.Agents).HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<NetworkDeviceEntity>(e =>
        {
            e.ToTable("network_devices");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(255).IsRequired();
            e.Property(x => x.Host).HasMaxLength(253).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.WebScheme).HasMaxLength(8);
            e.Property(x => x.SnmpVersion).HasMaxLength(8);
            e.Property(x => x.SnmpUser).HasMaxLength(64);
            e.Property(x => x.SnmpLevel).HasMaxLength(16);
            e.Property(x => x.SnmpAuth).HasMaxLength(16);
            e.Property(x => x.SnmpPrivacy).HasMaxLength(16);
            e.Property(x => x.SnmpWalkMax).HasDefaultValue(Bastion.Shared.Contracts.SnmpTypes.DefaultCount).ValueGeneratedNever();
            e.Property(x => x.SnmpWalkVendor).HasDefaultValue(true).ValueGeneratedNever();
            e.Property(x => x.Tr064User).HasMaxLength(64);
            e.Property(x => x.SshPort).HasDefaultValue(Bastion.Shared.Contracts.SshSteps.DefaultPort).ValueGeneratedNever();
            e.Property(x => x.SshUser).HasMaxLength(64);
            e.Property(x => x.SshSystem).HasMaxLength(32);
            e.Property(x => x.RestPort).HasDefaultValue(443).ValueGeneratedNever();
            e.Property(x => x.RestTls).HasDefaultValue(true).ValueGeneratedNever();
            e.Property(x => x.RestUser).HasMaxLength(64);
            e.Property(x => x.RestCertificate).HasMaxLength(64);
            e.Property(x => x.VmwarePort).HasDefaultValue(443).ValueGeneratedNever();
            e.Property(x => x.VmwareUser).HasMaxLength(128);
            e.Property(x => x.VmwareCertificate).HasMaxLength(64);
            e.Property(x => x.SshHostKey).HasMaxLength(160);
            e.Property(x => x.Secrets).HasMaxLength(4000);
            e.Property(x => x.Problem).HasMaxLength(500);
            e.Property(x => x.Ip).HasMaxLength(45);
            e.Property(x => x.Mac).HasMaxLength(17);
            e.Property(x => x.DataJson).HasColumnType("jsonb");
            e.Property(x => x.RemoteRuleJson).HasMaxLength(2000);
            e.Property(x => x.Notes).HasMaxLength(8000);
            e.HasIndex(x => x.Tags).HasMethod("gin");
            e.HasIndex(x => x.Name);
            // Wie bei Geräten mit Agent: Ein Kunde oder Standort mit Netzwerkgeräten lässt sich nicht löschen.
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Site).WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Monitor).WithMany().HasForeignKey(x => x.MonitorId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<AgentPortsEntity>(e =>
        {
            e.ToTable("agent_ports");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.DataJson).HasColumnType("jsonb");
            e.HasOne<AgentEntity>().WithOne().HasForeignKey<AgentPortsEntity>(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentTrafficEntity>(e =>
        {
            e.ToTable("agent_traffic");
            e.HasKey(x => new { x.AgentId, x.AtUtc });
            e.HasIndex(x => x.AtUtc);
            e.Property(x => x.RatesJson).HasColumnType("jsonb");
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<NetworkDeviceSampleEntity>(e =>
        {
            e.ToTable("network_device_samples");
            e.HasKey(x => new { x.DeviceId, x.AtUtc });
            e.HasIndex(x => x.AtUtc);
            e.Property(x => x.RatesJson).HasColumnType("jsonb");
            e.HasOne<NetworkDeviceEntity>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CustomerEntity>(e =>
        {
            e.ToTable("customers");
            e.HasKey(x => x.Id);
            e.Property(x => x.InheritedTags).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.MaintenanceNote).HasMaxLength(500);
            e.Property(x => x.MaintenanceBy).HasMaxLength(255);
            e.Property(x => x.SetupBy).HasMaxLength(255);
            e.Property(x => x.DeletionBy).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.AiNotes).HasMaxLength(4000);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.Property(x => x.Number).HasMaxLength(32);
            e.Property(x => x.Matchcode).HasMaxLength(64);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.Phone).HasMaxLength(64);
            e.Property(x => x.Website).HasMaxLength(300);
            e.Property(x => x.Street).HasMaxLength(200);
            e.Property(x => x.Zip).HasMaxLength(16);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.Country).HasMaxLength(100);
            e.Property(x => x.AgentInterfaceJson).HasMaxLength(1000);
            e.Property(x => x.RemoteRuleJson).HasMaxLength(2000);
            e.Property(x => x.RustDeskJson).HasMaxLength(1000);
            e.HasIndex(x => x.Name);
            e.HasIndex(x => x.Number);
        });
        modelBuilder.Entity<SiteEntity>(e =>
        {
            e.ToTable("sites");
            e.HasKey(x => x.Id);
            e.Property(x => x.Tags).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.InheritedTags).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.AgentInterfaceJson).HasMaxLength(1000);
            e.Property(x => x.RemoteRuleJson).HasMaxLength(2000);
            e.Property(x => x.MaintenanceNote).HasMaxLength(500);
            e.Property(x => x.MaintenanceBy).HasMaxLength(255);
            e.Property(x => x.SetupBy).HasMaxLength(255);
            e.Property(x => x.DeletionBy).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Address).HasMaxLength(800);
            e.Property(x => x.Street).HasMaxLength(500);
            e.Property(x => x.AddressExtra).HasMaxLength(200);
            e.Property(x => x.Zip).HasMaxLength(16);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.Country).HasMaxLength(100);
            e.Property(x => x.Phone).HasMaxLength(64);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.Property(x => x.EnrollmentTokenHash).IsRequired();
            e.Property(x => x.EnrollmentTokenProtected).IsRequired();
            e.HasIndex(x => x.EnrollmentTokenHash).IsUnique();
            e.HasIndex(x => new { x.CustomerId, x.Name });
            // Kunde mit Standorten lässt sich nicht löschen, die Standorte müssen erst weg.
            e.HasOne(x => x.Customer).WithMany(c => c.Sites).HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });
        // Ansprechpartner, Verknüpfungen und Logo gehören zum Kunden und verschwinden mit ihm.
        modelBuilder.Entity<CustomerContactEntity>(e =>
        {
            e.ToTable("customer_contacts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Position).HasMaxLength(200);
            e.Property(x => x.Email).HasMaxLength(200);
            e.Property(x => x.Phone).HasMaxLength(64);
            e.Property(x => x.Mobile).HasMaxLength(64);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.HasIndex(x => x.CustomerId);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<CustomerLinkEntity>(e =>
        {
            e.ToTable("customer_links");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Url).HasMaxLength(2000).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500);
            e.HasIndex(x => x.CustomerId);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ExtraNetworkEntity>(e =>
        {
            e.ToTable("extra_networks");
            e.HasKey(x => x.Id);
            e.Property(x => x.Net).HasMaxLength(20).IsRequired();
            e.Property(x => x.Description).HasMaxLength(100);
            e.Property(x => x.By).HasMaxLength(100);
            e.HasIndex(x => new { x.CustomerId, x.Net }).IsUnique();
            e.HasIndex(x => new { x.SiteId, x.Net }).IsUnique();
            e.HasIndex(x => new { x.AgentId, x.Net }).IsUnique();
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DeviceLinkEntity>(e =>
        {
            e.ToTable("device_links");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Url).HasMaxLength(2000).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500);
            e.HasIndex(x => x.AgentId);
            e.HasIndex(x => x.NetworkDeviceId);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<NetworkDeviceEntity>().WithMany().HasForeignKey(x => x.NetworkDeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<BrandingImageEntity>(e =>
        {
            e.ToTable("branding_images");
            e.HasKey(x => x.Kind);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.ContentType).HasMaxLength(32).IsRequired();
            e.Property(x => x.Data).IsRequired();
            e.Property(x => x.Hash).HasMaxLength(16).IsRequired();
        });
        modelBuilder.Entity<CustomerLogoEntity>(e =>
        {
            e.ToTable("customer_logos");
            e.HasKey(x => x.CustomerId);
            e.Property(x => x.ContentType).HasMaxLength(32).IsRequired();
            e.Property(x => x.Data).IsRequired();
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<InstallTokenEntity>(e =>
        {
            e.ToTable("install_tokens");
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).IsRequired();
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.Property(x => x.Os).HasMaxLength(16).IsRequired();
            e.Property(x => x.TokenPrefix).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.Note).HasMaxLength(Bastion.Server.Customers.InstallTokens.MaxNote).IsRequired();
            e.HasIndex(x => x.ExpiresUtc);
            // Standort weg = seine Installations-Tokens auch.
            e.HasOne(x => x.Site).WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.EnrolledAgentId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<AvailabilityEntity>(e =>
        {
            e.ToTable("agent_availability");
            e.HasKey(x => x.Id);
            e.Property(x => x.EndKind).HasMaxLength(16);
            e.HasIndex(x => new { x.AgentId, x.StartUtc });
            // Gerät gelöscht = Verlauf weg.
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MaintenancePeriodEntity>(e =>
        {
            e.ToTable("maintenance_periods", t => t.HasCheckConstraint("ck_maintenance_periods_owner", "num_nonnulls(agent_id, network_device_id, site_id, customer_id) = 1"));
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.EndUtc);
            e.HasOne<NetworkDeviceEntity>().WithMany().HasForeignKey(x => x.NetworkDeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.AgentId);
            e.HasIndex(x => x.SiteId);
            e.HasIndex(x => x.CustomerId);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MaintenanceWindowEntity>(e =>
        {
            e.ToTable("maintenance_windows", t => t.HasCheckConstraint("ck_maintenance_windows_owner", "num_nonnulls(site_id, customer_id, rule_id) <= 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Origin).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
            e.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
            // Regeln stehen als JSON in den Zuweisungen, deshalb kein Fremdschlüssel.
            e.HasIndex(x => x.RuleId).IsUnique();
        });
        modelBuilder.Entity<MaintenanceWindowDeviceEntity>(e =>
        {
            e.ToTable("maintenance_window_devices", t => t.HasCheckConstraint("ck_maintenance_window_devices_owner", "num_nonnulls(agent_id, network_device_id) = 1"));
            e.HasKey(x => x.Id);
            e.Ignore(x => x.Device);
            e.Property(x => x.LeftBy).HasMaxLength(255);
            e.HasIndex(x => new { x.WindowId, x.AgentId }).IsUnique();
            e.HasIndex(x => new { x.WindowId, x.NetworkDeviceId }).IsUnique();
            e.HasOne<MaintenanceWindowEntity>().WithMany(x => x.Devices).HasForeignKey(x => x.WindowId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<NetworkDeviceEntity>().WithMany().HasForeignKey(x => x.NetworkDeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ServerKeyEntity>(e =>
        {
            e.ToTable("server_keys");
            e.HasKey(x => x.Name);
            e.Property(x => x.Name).HasMaxLength(64);
            e.Property(x => x.ProtectedValue).IsRequired();
        });
        modelBuilder.Entity<UserEntity>(e =>
        {
            e.ToTable("users");
            e.HasKey(x => x.Id);
            e.Property(x => x.Username).HasMaxLength(64).IsRequired();
            e.Property(x => x.NormalizedUsername).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.NormalizedUsername).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(200);
            e.Property(x => x.Email).HasMaxLength(254);
            e.Property(x => x.PasswordHash).IsRequired();
            e.Property(x => x.SecurityStamp).HasMaxLength(64).IsRequired();
            e.Property(x => x.PageSize).HasDefaultValue(Bastion.Server.Users.PageSizes.Default);
            e.Property(x => x.OneRowTabs).HasDefaultValue(true).ValueGeneratedNever();
            e.Property(x => x.LongTables).HasDefaultValue(true).ValueGeneratedNever();
            // Eine Rolle mit Benutzern lässt sich nicht löschen.
            e.HasOne(x => x.Role).WithMany(r => r.Users).HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
            e.Ignore(x => x.Label);
        });
        modelBuilder.Entity<RoleEntity>(e =>
        {
            e.ToTable("roles");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Description).HasMaxLength(1000);
            e.HasIndex(x => x.Name).IsUnique();
        });
        modelBuilder.Entity<M365TenantEntity>(e =>
        {
            e.ToTable("m365_tenants");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CustomerId);
            e.HasIndex(x => x.Directory).IsUnique();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Directory).HasMaxLength(64);
            e.Property(x => x.Organization).HasMaxLength(255);
            e.Property(x => x.Domain).HasMaxLength(255);
            e.Property(x => x.App).HasMaxLength(64);
            e.Property(x => x.Service).HasMaxLength(64);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.ConnectedAs).HasMaxLength(255);
            e.Property(x => x.EmergencyJson).HasColumnType("jsonb").HasDefaultValue("[]").IsRequired();
            e.Property(x => x.TargetJson).HasColumnType("jsonb").HasDefaultValue("{}").IsRequired();
            e.Property(x => x.BackupNote).HasMaxLength(200).HasDefaultValue("").IsRequired();
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<M365AreaEntity>(e =>
        {
            e.ToTable("m365_areas");
            e.HasKey(x => new { x.TenantId, x.Kind });
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.SummaryJson).HasColumnType("jsonb");
            e.Property(x => x.Problem).HasMaxLength(1000);
            e.HasOne<M365TenantEntity>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<M365RunEntity>(e =>
        {
            e.ToTable("m365_runs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.TenantId, x.StartedUtc });
            e.Property(x => x.Kind).HasMaxLength(40);
            e.Property(x => x.Subject).HasMaxLength(300);
            e.Property(x => x.State).HasMaxLength(20);
            e.Property(x => x.By).HasMaxLength(64);
            e.Property(x => x.StepsJson).HasColumnType("jsonb").IsRequired();
            e.HasOne<M365TenantEntity>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<M365TemplateEntity>(e =>
        {
            e.ToTable("m365_templates");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.TenantId);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
            e.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
            e.HasOne<M365TenantEntity>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentSnapshotEntity>(e =>
        {
            e.ToTable("agent_snapshots");
            e.HasKey(x => new { x.AgentId, x.Kind });
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.DataJson).HasColumnType("jsonb").IsRequired();
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentReleaseEntity>(e =>
        {
            e.ToTable("agent_releases");
            e.HasIndex(x => new { x.Kind, x.Version }).IsUnique();
            e.Property(x => x.Kind).HasMaxLength(32);
            e.Property(x => x.Version).HasMaxLength(64);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Notes).HasMaxLength(4000);
            e.Ignore(x => x.Stored);
            e.Property(x => x.AddedBy).HasMaxLength(255);
            e.Property(x => x.ReleasedBy).HasMaxLength(255);
        });
        modelBuilder.Entity<BitLockerKeyEntity>(e =>
        {
            e.ToTable("bitlocker_keys");
            e.HasIndex(x => new { x.AgentId, x.Drive, x.KeyId }).IsUnique();
            e.Property(x => x.Drive).HasMaxLength(8);
            e.Property(x => x.KeyId).HasMaxLength(40);
            e.Property(x => x.Label).HasMaxLength(64);
            e.Property(x => x.Method).HasMaxLength(32);
            e.Property(x => x.State).HasMaxLength(16);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VmwareEntity>(e =>
        {
            e.ToTable("vmwares");
            e.HasKey(x => x.DeviceId);
            e.HasOne(x => x.Device).WithOne().HasForeignKey<VmwareEntity>(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Version).HasMaxLength(64);
        });
        modelBuilder.Entity<MikroTikEntity>(e =>
        {
            e.ToTable("mikrotiks");
            e.HasKey(x => x.DeviceId);
            e.HasOne(x => x.Device).WithOne().HasForeignKey<MikroTikEntity>(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Via).HasMaxLength(8);
            foreach (var name in new[] { nameof(MikroTikEntity.Version), nameof(MikroTikEntity.Latest), nameof(MikroTikEntity.Channel) }) e.Property(name).HasMaxLength(64);
            foreach (var name in new[] { nameof(MikroTikEntity.BackupProblem), nameof(MikroTikEntity.FlowProblem) }) e.Property(name).HasMaxLength(500);
        });
        modelBuilder.Entity<MikroTikBackupEntity>(e =>
        {
            e.ToTable("mikrotik_backups");
            e.HasIndex(x => new { x.DeviceId, x.AtUtc });
            e.HasOne(x => x.Device).WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Version).HasMaxLength(64);
            e.Property(x => x.Reason).HasMaxLength(300);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<MikroTikTemplateEntity>(e =>
        {
            e.ToTable("mikrotik_templates");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<MikroTikRunEntity>(e =>
        {
            e.ToTable("mikrotik_runs");
            e.HasIndex(x => x.CreatedUtc);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<MikroTikFlowEntity>(e =>
        {
            e.ToTable("mikrotik_flows");
            e.HasKey(x => new { x.DeviceId, x.AtUtc });
            e.HasOne<NetworkDeviceEntity>().WithMany().HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<FirewallEntity>(e =>
        {
            e.ToTable("firewalls");
            e.HasKey(x => x.AgentId);
            e.HasOne(x => x.Agent).WithOne().HasForeignKey<FirewallEntity>(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.Version).HasMaxLength(255);
            e.Property(x => x.Sha256).HasMaxLength(64);
            foreach (var name in new[] { nameof(FirewallEntity.Problem), nameof(FirewallEntity.FlowProblem) }) e.Property(name).HasMaxLength(500);
        });
        modelBuilder.Entity<FirewallTemplateEntity>(e =>
        {
            e.ToTable("firewall_templates");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<FirewallRunEntity>(e =>
        {
            e.ToTable("firewall_runs");
            e.HasIndex(x => x.CreatedUtc);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<FirewallFlowEntity>(e =>
        {
            e.ToTable("firewall_flows");
            e.HasKey(x => new { x.AgentId, x.AtUtc });
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ConfigBackupEntity>(e =>
        {
            e.ToTable("config_backups");
            e.HasIndex(x => new { x.AgentId, x.Sha256 }).IsUnique();
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Account).HasMaxLength(200);
            e.Property(x => x.Version).HasMaxLength(255);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<BitLockerArchiveEntity>(e =>
        {
            e.ToTable("bitlocker_archive");
            e.HasIndex(x => x.KeyId);
            e.HasIndex(x => x.AgentId);
            e.Property(x => x.Drive).HasMaxLength(8);
            e.Property(x => x.KeyId).HasMaxLength(40);
            e.Property(x => x.Label).HasMaxLength(64);
        });
        modelBuilder.Entity<RustDeskDeviceEntity>(e =>
        {
            e.ToTable("rustdesk_devices");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.AgentId).ValueGeneratedNever();
            e.Property(x => x.Access).HasMaxLength(16);
            e.Property(x => x.Choice).HasMaxLength(16);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.RustDeskId).HasMaxLength(32);
            e.Property(x => x.Version).HasMaxLength(32);
            e.Property(x => x.Message).HasMaxLength(500);
            e.HasOne<AgentEntity>().WithOne().HasForeignKey<RustDeskDeviceEntity>(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<FavoriteEntity>(e =>
        {
            e.ToTable("favorites");
            e.HasKey(x => new { x.UserId, x.Kind, x.TargetId });
            e.HasIndex(x => x.TargetId);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VmLinkEntity>(e =>
        {
            e.ToTable("vm_links");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.GuestId).HasMaxLength(64);
            e.Property(x => x.GuestName).HasMaxLength(200);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VmBackupExemptEntity>(e =>
        {
            e.ToTable("vm_backup_exempts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CustomerId, x.Kind, x.GuestId });
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.GuestId).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Reason).HasMaxLength(300);
            e.Property(x => x.By).HasMaxLength(255);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AiCommandEntity>(e =>
        {
            e.ToTable("ai_commands");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.WindowsShell).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<AiCommandRunEntity>(e =>
        {
            e.ToTable("ai_command_runs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AgentId, x.StartedUtc });
            e.HasIndex(x => x.StartedUtc);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Shell).HasMaxLength(16);
            e.Property(x => x.Actor).HasMaxLength(64);
            e.Property(x => x.Problem).HasMaxLength(1000);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AiCommandEntity>().WithMany().HasForeignKey(x => x.CommandId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<WorkflowEntity>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Origin).HasMaxLength(20);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<WorkflowVersionEntity>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.SavedBy).HasMaxLength(255);
            e.HasIndex(x => new { x.WorkflowId, x.Number }).IsUnique();
            e.HasOne<WorkflowEntity>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<WorkflowRunEntity>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Trigger).HasMaxLength(40);
            e.Property(x => x.State).HasMaxLength(20);
            e.Property(x => x.Branch).HasMaxLength(10);
            e.Property(x => x.By).HasMaxLength(255);
            e.HasIndex(x => new { x.WorkflowId, x.StartedUtc });
            e.HasIndex(x => new { x.DeviceId, x.StartedUtc });
            e.HasIndex(x => x.ParentId);
            e.HasIndex(x => x.WakeUtc).HasFilter("finished_utc IS NULL");
            e.HasOne<WorkflowEntity>().WithMany().HasForeignKey(x => x.WorkflowId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<WorkflowMarkEntity>(e => { e.HasKey(x => x.Key); e.Property(x => x.Key).HasMaxLength(60); });
        modelBuilder.Entity<WorkflowRecordEntity>(e => e.HasIndex(x => x.AtUtc));
        modelBuilder.Entity<WorkflowNoticeEntity>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.AtUtc });
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<WorkflowDigestEntity>(e => e.HasIndex(x => x.DueUtc));
        modelBuilder.Entity<NotifyRuleEntity>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
        });
        modelBuilder.Entity<NotifyDeliveryEntity>(e =>
        {
            foreach (var name in new[] { nameof(NotifyDeliveryEntity.Event), nameof(NotifyDeliveryEntity.Kind), nameof(NotifyDeliveryEntity.State), nameof(NotifyDeliveryEntity.Channel), nameof(NotifyDeliveryEntity.Via) }) e.Property(name).HasMaxLength(20);
            foreach (var name in new[] { nameof(NotifyDeliveryEntity.Rule), nameof(NotifyDeliveryEntity.Incident), nameof(NotifyDeliveryEntity.Source) }) e.Property(name).HasMaxLength(200);
            e.HasIndex(x => x.CreatedUtc);
            e.HasIndex(x => x.DueUtc).HasFilter("state IN ('waiting', 'held')");
            e.HasIndex(x => x.Incident).HasFilter("closed_utc IS NULL");
            e.HasIndex(x => new { x.RuleId, x.Source });
            e.HasOne<NotifyRuleEntity>().WithMany().HasForeignKey(x => x.RuleId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<NotifyMarkEntity>(e => { e.HasKey(x => x.Key); e.Property(x => x.Key).HasMaxLength(60); });
        modelBuilder.Entity<ScriptCategoryEntity>(e =>
        {
            e.ToTable("script_categories");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(64);
        });
        modelBuilder.Entity<ScriptEntity>(e =>
        {
            e.ToTable("scripts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Key).IsUnique();
            e.HasIndex(x => x.Name).IsUnique();
            e.Ignore(x => x.State);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Origin).HasMaxLength(16);
            e.Property(x => x.OriginName).HasMaxLength(200);
            e.Property(x => x.Path).HasMaxLength(400);
            e.Property(x => x.License).HasMaxLength(100);
            e.Property(x => x.Author).HasMaxLength(100);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Current).WithMany().HasForeignKey(x => x.CurrentId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Release).WithMany().HasForeignKey(x => x.ReleasedId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<ScriptVersionEntity>(e =>
        {
            e.ToTable("script_versions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.ScriptId, x.Number }).IsUnique();
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.Commit).HasMaxLength(64);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.ReleasedBy).HasMaxLength(64);
            e.HasOne(x => x.Script).WithMany().HasForeignKey(x => x.ScriptId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CommunityImportEntity>(e =>
        {
            e.HasIndex(x => new { x.Kind, x.Local });
            e.HasIndex(x => x.Entry);
            e.HasOne<CommunitySourceEntity>().WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<CommunityShareEntity>(e =>
        {
            e.HasIndex(x => new { x.Kind, x.Local });
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<CommunityVoteEntity>().HasIndex(x => new { x.Issue, x.GitHubId, x.Kind }).IsUnique();
        modelBuilder.Entity<CommunityTalkEntity>(e =>
        {
            e.HasKey(x => x.Issue);
            e.Property(x => x.Issue).ValueGeneratedNever();
        });
        modelBuilder.Entity<CommunityReadEntity>(e =>
        {
            e.HasKey(x => new { x.UserId, x.Issue });
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<GitHubAccountEntity>(e =>
        {
            e.HasIndex(x => x.UserId).IsUnique();
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ScriptSourceEntity>(e =>
        {
            e.ToTable("script_sources");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Repository).HasMaxLength(200);
            e.Property(x => x.Branch).HasMaxLength(200);
            e.Property(x => x.Path).HasMaxLength(400);
            e.Property(x => x.License).HasMaxLength(100);
            e.Property(x => x.Commit).HasMaxLength(64);
            e.Property(x => x.Error).HasMaxLength(400);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<ConditionHoldEntity>(e =>
        {
            e.ToTable("condition_holds");
            e.HasKey(x => new { x.AgentId, x.Key });
            e.Property(x => x.Key).HasMaxLength(32);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ConditionValueEntity>(e =>
        {
            e.ToTable("condition_values");
            e.HasKey(x => new { x.AgentId, x.Key });
            e.Property(x => x.Key).HasMaxLength(600);
            e.Property(x => x.Value).HasMaxLength(2000);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ScriptRunEntity>(e =>
        {
            e.ToTable("script_runs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AgentId, x.StartedUtc });
            e.HasIndex(x => x.StartedUtc);
            e.HasIndex(x => new { x.CheckId, x.AgentId, x.ResultUtc });
            e.Property(x => x.Block).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Occasion).HasMaxLength(16);
            e.Property(x => x.Actor).HasMaxLength(64);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Message).HasMaxLength(500);
            e.Property(x => x.Problem).HasMaxLength(1000);
            e.Property(x => x.Trouble).HasMaxLength(1000);
            e.Property(x => x.Program).HasMaxLength(400);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ScriptEntity>().WithMany().HasForeignKey(x => x.ScriptId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<ScriptBatchEntity>().WithMany().HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<ScriptBatchEntity>(e =>
        {
            e.ToTable("script_batches");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CreatedUtc);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Actor).HasMaxLength(64);
            e.HasOne<ScriptEntity>().WithMany().HasForeignKey(x => x.ScriptId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<ScriptBatchDeviceEntity>(e =>
        {
            e.ToTable("script_batch_devices");
            e.HasKey(x => new { x.BatchId, x.AgentId });
            e.Property(x => x.Problem).HasMaxLength(1000);
            e.HasOne<ScriptBatchEntity>().WithMany(b => b.Devices).HasForeignKey(x => x.BatchId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SnmpTemplateEntity>(e =>
        {
            e.ToTable("snmp_templates");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name).IsUnique();
            foreach (var text in new[] { nameof(SnmpTemplateEntity.Name), nameof(SnmpTemplateEntity.Category), nameof(SnmpTemplateEntity.Maker), nameof(SnmpTemplateEntity.DeviceClass) }) e.Property(text).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(2000);
            e.Property(x => x.User).HasMaxLength(64);
            foreach (var way in new[] { nameof(SnmpTemplateEntity.Version), nameof(SnmpTemplateEntity.Level), nameof(SnmpTemplateEntity.Auth), nameof(SnmpTemplateEntity.Privacy) }) e.Property(way).HasMaxLength(16);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<InstallFailureEntity>(e =>
        {
            e.ToTable("install_failures");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AgentId, x.AtUtc });
            e.HasIndex(x => x.AtUtc);
            e.Property(x => x.Action).HasMaxLength(16);
            e.Property(x => x.Key).HasMaxLength(400);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.Cause).HasMaxLength(16);
            e.Property(x => x.Detail).HasMaxLength(400);
            e.Property(x => x.JobId).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<QueuedActionEntity>(e =>
        {
            e.ToTable("queued_actions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AgentId, x.State });
            e.Property(x => x.Kind).HasMaxLength(64);
            e.Property(x => x.Action).HasMaxLength(64);
            e.Property(x => x.Details).HasMaxLength(2000);
            e.Property(x => x.Permission).HasMaxLength(64);
            e.Property(x => x.UserName).HasMaxLength(64);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.JobId).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PackageTakeoverEntity>(e =>
        {
            e.ToTable("package_takeovers");
            e.HasKey(x => x.Id);
            // Dasselbe Paket wartet auf einem Gerät höchstens einmal.
            e.HasIndex(x => new { x.AgentId, x.Source, x.Package }).IsUnique().HasFilter("status IN ('waiting', 'running')");
            e.HasIndex(x => x.CreatedUtc);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.Package).HasMaxLength(128);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Status).HasMaxLength(16);
            e.Property(x => x.Message).HasMaxLength(500);
            e.Property(x => x.JobId).HasMaxLength(64);
            e.Property(x => x.RequestedBy).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<DeviceChangeEntity>(e =>
        {
            e.ToTable("device_changes");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AgentId, x.Id });
            e.HasIndex(x => x.AtUtc);
            e.Property(x => x.Area).HasMaxLength(16);
            e.Property(x => x.Kind).HasMaxLength(8);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.Before).HasMaxLength(300);
            e.Property(x => x.After).HasMaxLength(300);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AgentLogEntity>(e =>
        {
            e.ToTable("agent_logs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AgentId, x.Id });
            e.HasIndex(x => x.AtUtc);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TemplateEntity>(e =>
        {
            e.ToTable("templates");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Kind, x.BuiltIn }).IsUnique();
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.BuiltIn).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Hint).HasMaxLength(500);
            e.Property(x => x.Json).HasColumnType("jsonb");
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<CheckPackageEntity>(e =>
        {
            e.ToTable("check_packages");
            e.HasKey(x => x.Id);
            e.Ignore(x => x.Branches);
            e.Property(x => x.BranchesJson).HasColumnType("jsonb");
            e.Property(x => x.ExceptionsJson).HasColumnType("jsonb");
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<CheckEntity>(e =>
        {
            e.ToTable("checks", t => t.HasCheckConstraint("ck_checks_owner", "num_nonnulls(agent_id, network_device_id, m365_tenant_id, package_id) = 1"));
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.AgentId);
            e.HasIndex(x => x.PackageId);
            // Höchstens ein automatischer Ping-Check je Netzwerkgerät.
            e.HasIndex(x => x.NetworkDeviceId);
            e.HasIndex(x => x.NetworkDeviceId, "ix_checks_network_device_auto").IsUnique().HasFilter("auto");
            e.Ignore(x => x.Settings);
            e.Ignore(x => x.Limits);
            e.Property(x => x.Sensor).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.SettingsJson).HasColumnType("jsonb");
            e.Property(x => x.LimitsJson).HasColumnType("jsonb");
            e.Property(x => x.DetachedFrom).HasMaxLength(100);
            e.Property(x => x.DeletedBy).HasMaxLength(64);
            // Was im Papierkorb liegt, sieht nur CheckTrash.
            e.HasQueryFilter(x => x.DeletedUtc == null);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.UpdatedBy).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<NetworkDeviceEntity>().WithMany().HasForeignKey(x => x.NetworkDeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.M365TenantId);
            e.Property(x => x.M365TenantId).HasColumnName("m365_tenant_id");
            e.HasOne<M365TenantEntity>().WithMany().HasForeignKey(x => x.M365TenantId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CheckPackageEntity>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CheckOverrideEntity>(e =>
        {
            e.ToTable("check_overrides");
            e.HasKey(x => new { x.CheckId, x.AgentId });
            e.HasIndex(x => x.AgentId);
            e.Property(x => x.By).HasMaxLength(64);
            // Wie beim letzten Stand ohne Fremdschlüssel auf das Gerät.
            e.HasOne<CheckEntity>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CheckMemoryEntity>(e =>
        {
            e.ToTable("check_memories");
            e.HasKey(x => new { x.CheckId, x.DeviceId });
            e.Property(x => x.Json).HasColumnType("jsonb");
            e.HasOne<CheckEntity>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CheckStateEntity>(e =>
        {
            // Ohne Fremdschlüssel auf das Gerät: Es kann eins mit Agent oder ein Netzwerkgerät sein. Verwaistes räumt RemovalCleanupService weg.
            e.ToTable("check_states");
            e.HasKey(x => new { x.CheckId, x.DeviceId });
            e.HasIndex(x => x.DeviceId);
            e.Property(x => x.Message).HasMaxLength(CheckDto.MaxMessage);
            e.Property(x => x.ValuesJson).HasColumnType("jsonb");
            e.HasOne<CheckEntity>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CheckAlarmEntity>(e =>
        {
            e.ToTable("check_alarms");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DeviceId, x.CheckId });
            e.HasIndex(x => x.StartedUtc);
            // Je Check und Gerät höchstens eine offene Störung.
            e.HasIndex(x => new { x.CheckId, x.DeviceId }).IsUnique().AreNullsDistinct(false).HasFilter("ended_utc IS NULL").HasDatabaseName("ix_check_alarms_open");
            e.Property(x => x.HandledBy).HasMaxLength(100);
            e.Property(x => x.HandledNote).HasMaxLength(500);
            e.Property(x => x.EndReason).HasMaxLength(200);
            e.HasOne<CheckEntity>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AlarmSolutionEntity>(e =>
        {
            e.ToTable("alarm_solutions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.CheckId);
            e.HasIndex(x => x.JobId);
            e.HasIndex(x => new { x.Sensor, x.Name });
            e.HasIndex(x => x.DeviceId);
            e.Property(x => x.Sensor).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Device).HasMaxLength(255);
            e.Property(x => x.Text).HasMaxLength(AlarmSolutionEntity.MaxText);
            e.Property(x => x.By).HasMaxLength(255);
            e.Property(x => x.ChangedBy).HasMaxLength(255);
            e.HasOne<CheckEntity>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<JobEntity>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CheckResultEntity>(e =>
        {
            e.ToTable("check_results");
            e.HasKey(x => new { x.CheckId, x.DeviceId, x.AtUtc });
            e.HasIndex(x => x.DeviceId);
            e.HasIndex(x => x.AtUtc);
            e.Property(x => x.Message).HasMaxLength(CheckDto.MaxMessage);
            e.Property(x => x.ValuesJson).HasColumnType("jsonb");
            e.HasOne<CheckEntity>().WithMany().HasForeignKey(x => x.CheckId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SensorPackageEntity>(e =>
        {
            e.ToTable("sensor_packages");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Sensor, x.Version }).IsUnique();
            e.Property(x => x.Sensor).HasMaxLength(32);
            e.Property(x => x.Version).HasMaxLength(16);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.AddedBy).HasMaxLength(64);
            e.Property(x => x.ReleasedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<DeviceSensorEntity>(e =>
        {
            e.ToTable("device_sensors");
            e.HasKey(x => new { x.AgentId, x.Sensor });
            e.Property(x => x.Sensor).HasMaxLength(32);
            e.Property(x => x.Version).HasMaxLength(16);
            e.Property(x => x.FailedVersion).HasMaxLength(16);
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.Note).HasMaxLength(500);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ToolReleaseEntity>(e =>
        {
            e.ToTable("tool_releases");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.Tool, x.Version }).IsUnique();
            e.Property(x => x.Tool).HasMaxLength(16);
            e.Property(x => x.Version).HasMaxLength(64);
            e.Property(x => x.FilesJson).HasColumnType("jsonb");
            e.Property(x => x.ReleasedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<DeviceToolEntity>(e =>
        {
            e.ToTable("device_tools");
            e.HasKey(x => new { x.AgentId, x.Tool });
            e.Property(x => x.Tool).HasMaxLength(16);
            e.Property(x => x.Version).HasMaxLength(64);
            e.Property(x => x.LoadedFrom).HasMaxLength(16);
            e.Property(x => x.FailedVersion).HasMaxLength(64);
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.Own).HasMaxLength(32);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SpeedTestEntity>(e =>
        {
            e.ToTable("speed_tests");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.AgentId, x.AtUtc });
            e.Property(x => x.Id).HasMaxLength(64);
            e.Property(x => x.Target).HasMaxLength(16);
            e.Property(x => x.Place).HasMaxLength(100);
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.RequestedBy).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PackageMappingEntity>(e =>
        {
            e.ToTable("package_mappings");
            e.HasKey(x => new { x.Source, x.Program, x.Package });
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.Program).HasMaxLength(200);
            e.Property(x => x.Package).HasMaxLength(128);
            e.Property(x => x.DecidedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<UpdateEventEntity>(e =>
        {
            e.ToTable("update_events");
            e.HasKey(x => new { x.AgentId, x.Source, x.UpdateId, x.AtUtc });
            e.HasIndex(x => x.AtUtc);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.UpdateId).HasMaxLength(128);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Severity).HasMaxLength(32);
            e.Property(x => x.Kb).HasMaxLength(32);
            e.Property(x => x.Client).HasMaxLength(200);
            e.Property(x => x.Reason).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PatchCategoryEntity>(e =>
        {
            e.ToTable("patch_categories");
            e.HasKey(x => x.Id);
            e.Property(x => x.CategoryId).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Type).HasMaxLength(32);
            e.Property(x => x.Severity).HasMaxLength(16);
            e.HasIndex(x => x.CategoryId).IsUnique();
        });
        modelBuilder.Entity<PatchPolicyEntity>(e =>
        {
            // Regeln stehen als JSON in den Zuweisungen, deshalb kein Fremdschlüssel.
            e.ToTable("patch_policies");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Mode).HasMaxLength(16);
            e.Property(x => x.ApprovalsJson).HasColumnType("jsonb");
            e.Property(x => x.Schedule).HasMaxLength(16);
            e.Property(x => x.Missed).HasMaxLength(16);
            e.Property(x => x.Repeat).HasMaxLength(16);
            e.Property(x => x.Restart).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
        });
        modelBuilder.Entity<PatchBlockEntity>(e =>
        {
            e.ToTable("patch_blocks", t => t.HasCheckConstraint("ck_patch_blocks_scope", "num_nonnulls(customer_id, rule_id) <= 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Criterion).HasMaxLength(16);
            e.Property(x => x.Value).HasMaxLength(300);
            e.Property(x => x.Effect).HasMaxLength(16);
            e.Property(x => x.Comment).HasMaxLength(1000);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PatchPlanEntity>(e =>
        {
            e.ToTable("patch_plans");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.State, x.DueUtc });
            // Je Gerät und Update wartet höchstens ein Plan.
            e.HasIndex(x => new { x.AgentId, x.UpdateId }).IsUnique().HasFilter("state = 'planned'");
            e.Property(x => x.UpdateId).HasMaxLength(128);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Kb).HasMaxLength(32);
            e.Property(x => x.Mode).HasMaxLength(16);
            e.Property(x => x.Restart).HasMaxLength(16);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PatchRunEntity>(e =>
        {
            e.ToTable("patch_runs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.State);
            e.HasIndex(x => x.StartedUtc);
            // Zu jedem Termin gibt es je Gerät genau einen Durchgang nach Richtlinie.
            e.HasIndex(x => new { x.AgentId, x.SlotUtc }).IsUnique().HasFilter("policy_id IS NOT NULL");
            e.HasIndex(x => new { x.AgentId, x.JobId });
            e.Property(x => x.By).HasMaxLength(255);
            e.Property(x => x.Occasion).HasMaxLength(16);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.JobId).HasMaxLength(64);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.Restart).HasMaxLength(16);
            e.Property(x => x.RestartState).HasMaxLength(16);
            e.Property(x => x.RestartJobId).HasMaxLength(64);
            e.Property(x => x.RestartMessage).HasMaxLength(1000);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PatchItemEntity>(e =>
        {
            e.ToTable("patch_items");
            e.HasKey(x => new { x.RunId, x.UpdateId });
            e.Property(x => x.UpdateId).HasMaxLength(128);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.Kb).HasMaxLength(32);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.HasOne<PatchRunEntity>().WithMany(x => x.Items).HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<JobEntity>(e =>
        {
            // Regeln stehen als JSON in den Zuweisungen, deshalb kein Fremdschlüssel.
            e.ToTable("jobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.OptionsJson).HasColumnType("jsonb");
            e.Property(x => x.Schedule).HasMaxLength(16);
            e.Property(x => x.Repeat).HasMaxLength(16);
            e.Property(x => x.Holidays).HasMaxLength(8);
            e.Property(x => x.Secure).HasMaxLength(16);
            e.Property(x => x.WavesJson).HasColumnType("jsonb");
            e.Property(x => x.OnceAt).HasColumnType("timestamp without time zone");
            e.Property(x => x.FirstAt).HasColumnType("timestamp without time zone");
            e.Property(x => x.Alarm).HasMaxLength(16);
            e.Property(x => x.WarnAlarm).HasMaxLength(16).HasDefaultValue("warn");
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
            e.Property(x => x.CancelledBy).HasMaxLength(255);
        });
        modelBuilder.Entity<JobRunEntity>(e =>
        {
            e.ToTable("job_runs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.JobId, x.AgentId, x.SlotUtc });
            e.HasIndex(x => new { x.AgentId, x.SlotUtc });
            e.HasIndex(x => x.SlotUtc);
            e.HasIndex(x => x.State).HasFilter("state IN ('waiting', 'running')").HasDatabaseName("ix_job_runs_state_open");
            // Je Job und Gerät wartet oder läuft höchstens einer.
            e.HasIndex(x => new { x.JobId, x.AgentId }).IsUnique().HasFilter("state IN ('waiting', 'running')").HasDatabaseName("ix_job_runs_open");
            // Der Zeitplan, das Gerät und jemand in der Oberfläche können gleichzeitig dran sein, dann gilt der erste.
            e.Property(x => x.State).HasMaxLength(16).IsConcurrencyToken();
            e.Property(x => x.Occasion).HasMaxLength(16);
            e.Property(x => x.By).HasMaxLength(255);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.Property(x => x.AckBy).HasMaxLength(255);
            e.Property(x => x.AckNote).HasMaxLength(500);
            e.Property(x => x.StepJson).HasColumnType("jsonb");
            e.Ignore(x => x.Open);
            e.HasQueryFilter(x => !x.Removed);
            e.HasOne(x => x.Job).WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<BlockFileEntity>(e =>
        {
            e.ToTable("block_files");
            e.HasKey(x => x.Sha256);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(255);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
        });
        modelBuilder.Entity<BaselineEntity>(e =>
        {
            // Regeln stehen als JSON in den Zuweisungen, deshalb kein Fremdschlüssel.
            e.ToTable("baselines");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(1000);
            e.Property(x => x.Block).HasMaxLength(32);
            e.Property(x => x.Level).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
        });
        modelBuilder.Entity<TelegramLinkEntity>(e =>
        {
            e.ToTable("telegram_links");
            e.HasKey(x => x.UserId);
            e.HasIndex(x => x.ChatId).IsUnique();
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<TelegramAskEntity>(e =>
        {
            e.ToTable("telegram_asks");
            e.HasKey(x => x.Hash);
            e.HasIndex(x => x.RunId);
            e.Property(x => x.Hash).HasMaxLength(64);
            e.Property(x => x.Step).HasMaxLength(64);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<BaselineStateEntity>(e =>
        {
            // Ohne Verweis auf die Vorgabe: Nach dem Löschen muss Bastion auf dem Gerät noch zurückstellen.
            e.ToTable("baseline_states");
            e.HasKey(x => new { x.AgentId, x.BaselineId });
            e.HasIndex(x => x.BaselineId);
            e.Property(x => x.Block).HasMaxLength(32);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Level).HasMaxLength(16);
            e.Property(x => x.Message).HasMaxLength(500);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<JobAlarmEntity>(e =>
        {
            e.ToTable("job_alarms");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.StartedUtc);
            e.HasIndex(x => new { x.JobId, x.AgentId }).IsUnique().HasFilter("ended_utc IS NULL").HasDatabaseName("ix_job_alarms_open");
            e.Property(x => x.Level).HasMaxLength(16);
            e.Property(x => x.EndReason).HasMaxLength(200);
            e.Property(x => x.HandledBy).HasMaxLength(100);
            e.Property(x => x.HandledNote).HasMaxLength(500);
            e.HasOne<JobEntity>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CredentialEntity>(e =>
        {
            e.ToTable("credentials", t => t.HasCheckConstraint("ck_credentials_place", "num_nonnulls(customer_id, site_id, agent_id) = 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(8);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Host).HasMaxLength(45);
            e.Property(x => x.User).HasMaxLength(104);
            e.Property(x => x.Domain).HasMaxLength(255);
            e.Property(x => x.Note).HasMaxLength(1000);
            e.Property(x => x.Applies).HasMaxLength(16);
            e.Property(x => x.LastUsedBy).HasMaxLength(255);
            e.Property(x => x.LastUsedOn).HasMaxLength(255);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CredentialHideEntity>(e =>
        {
            e.ToTable("credential_hides");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.CredentialId, x.SiteId, x.AgentId }).IsUnique().AreNullsDistinct(false);
            e.HasOne<CredentialEntity>().WithMany().HasForeignKey(x => x.CredentialId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CredentialUseEntity>(e =>
        {
            e.ToTable("credential_uses");
            e.HasKey(x => new { x.CredentialId, x.AgentId, x.UserId });
            e.HasOne<CredentialEntity>().WithMany().HasForeignKey(x => x.CredentialId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SshHostKeyEntity>(e =>
        {
            e.ToTable("ssh_host_keys");
            e.HasKey(x => new { x.AgentId, x.Host, x.Port });
            e.Property(x => x.Host).HasMaxLength(45);
            e.Property(x => x.Fingerprint).HasMaxLength(200);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<SoftwareSetEntity>(e =>
        {
            e.ToTable("software_sets");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.ItemsJson).HasColumnType("jsonb");
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
            e.HasIndex(x => x.Name).IsUnique();
        });
        modelBuilder.Entity<PackageConfigEntity>(e =>
        {
            // Regeln stehen als JSON in den Zuweisungen, deshalb kein Fremdschlüssel.
            e.ToTable("package_configs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Source).HasMaxLength(32);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.RunAs).HasMaxLength(16);
            e.Property(x => x.What).HasMaxLength(16);
            e.Property(x => x.PackagesJson).HasColumnType("jsonb");
            e.HasOne<SoftwareSetEntity>().WithMany().HasForeignKey(x => x.SetId).OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.Schedule).HasMaxLength(16);
            e.Property(x => x.Missed).HasMaxLength(16);
            e.Property(x => x.OnceAt).HasColumnType("timestamp without time zone");
            e.Property(x => x.Repeat).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
        });
        modelBuilder.Entity<PackageExceptionEntity>(e =>
        {
            e.ToTable("package_exceptions", t => t.HasCheckConstraint("ck_package_exceptions_scope", "num_nonnulls(customer_id, rule_id) <= 1"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Source).HasMaxLength(32);
            e.Property(x => x.PackageId).HasMaxLength(256);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.Reason).HasMaxLength(1000);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PackagePassEntity>(e =>
        {
            e.ToTable("package_passes");
            e.HasKey(x => x.Id);
            // Zu jedem Termin gibt es je Gerät und Konfiguration genau einen Durchgang.
            e.HasIndex(x => new { x.ConfigId, x.AgentId, x.SlotUtc }).IsUnique();
            e.HasIndex(x => x.State);
            e.HasIndex(x => x.SlotUtc);
            e.Property(x => x.Occasion).HasMaxLength(16);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.ScanJobId).HasMaxLength(64);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.HasOne<PackageConfigEntity>().WithMany().HasForeignKey(x => x.ConfigId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PackageJobEntity>(e =>
        {
            e.ToTable("package_jobs");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.State);
            e.HasIndex(x => new { x.Source, x.AtUtc });
            e.HasIndex(x => new { x.AgentId, x.JobId });
            e.HasIndex(x => new { x.AgentId, x.PackageId });
            // Übersprungenes schreibt Bastion fort, statt bei jedem Durchgang eine neue Zeile anzulegen.
            e.HasIndex(x => new { x.ConfigId, x.AgentId, x.PackageId }).IsUnique().HasFilter("state = 'skipped' AND config_id IS NOT NULL");
            e.Property(x => x.By).HasMaxLength(255);
            e.Property(x => x.Occasion).HasMaxLength(16);
            e.Property(x => x.Source).HasMaxLength(32);
            e.Property(x => x.PackageId).HasMaxLength(256);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.Action).HasMaxLength(16);
            e.Property(x => x.FromVersion).HasMaxLength(128);
            e.Property(x => x.Version).HasMaxLength(128);
            e.Property(x => x.RunAs).HasMaxLength(16);
            e.Property(x => x.Parameters).HasMaxLength(500);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Reason).HasMaxLength(16);
            e.Property(x => x.JobId).HasMaxLength(64);
            e.Property(x => x.Cause).HasMaxLength(16);
            e.Property(x => x.Message).HasMaxLength(1000);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<OwnPackageEntity>(e =>
        {
            e.ToTable("own_packages");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Slug).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.InstalledAs).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.UpdatedBy).HasMaxLength(255);
            // Mit dem Kunden gehen auch seine Pakete, die Dateien räumt der Paketspeicher weg.
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<OwnVersionEntity>(e =>
        {
            e.ToTable("own_versions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.PackageId, x.Version }).IsUnique();
            e.Property(x => x.Version).HasMaxLength(64);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Mark).HasMaxLength(200);
            e.Property(x => x.Publisher).HasMaxLength(200);
            e.Property(x => x.Signer).HasMaxLength(200);
            e.Property(x => x.Arch).HasMaxLength(8);
            e.Property(x => x.ProductCode).HasMaxLength(64);
            e.Property(x => x.UpgradeCode).HasMaxLength(64);
            e.Property(x => x.Shown).HasMaxLength(128);
            e.Property(x => x.CodesJson).HasColumnType("jsonb");
            e.Property(x => x.CreatedBy).HasMaxLength(255);
            e.Property(x => x.ReleasedBy).HasMaxLength(255);
            e.HasOne<OwnPackageEntity>().WithMany(x => x.Versions).HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<OwnVersionFileEntity>(e =>
        {
            e.ToTable("own_version_files");
            e.HasKey(x => new { x.VersionId, x.Position });
            e.HasIndex(x => x.Sha256);
            e.Property(x => x.Name).HasMaxLength(255);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.HasOne<OwnVersionEntity>().WithMany(x => x.Files).HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<OwnFileEntity>().WithMany().HasForeignKey(x => x.Sha256).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<OwnFileEntity>(e =>
        {
            e.ToTable("own_files");
            e.HasKey(x => x.Sha256);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasOne<OwnStoreEntity>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OwnStoreEntity>().WithMany().HasForeignKey(x => x.MoveTo).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<OwnStoreEntity>(e =>
        {
            e.ToTable("own_stores");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Standard).IsUnique().HasFilter("standard");
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.SettingsJson).HasColumnType("jsonb");
            e.Property(x => x.Error).HasMaxLength(1000);
        });
        modelBuilder.Entity<BackupStoreEntity>(e =>
        {
            e.ToTable("backup_stores");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.SettingsJson).HasColumnType("jsonb");
            e.Property(x => x.Error).HasMaxLength(1000);
        });
        modelBuilder.Entity<BackupCopyEntity>(e =>
        {
            e.ToTable("backup_copies");
            e.HasKey(x => new { x.StoreId, x.Name });
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Reason).HasMaxLength(32);
            e.Property(x => x.Version).HasMaxLength(64);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Error).HasMaxLength(1000);
            e.HasOne<BackupStoreEntity>().WithMany().HasForeignKey(x => x.StoreId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<OwnInstallEntity>(e =>
        {
            e.ToTable("own_installs");
            e.HasKey(x => new { x.AgentId, x.PackageId });
            e.Property(x => x.Version).HasMaxLength(64);
            e.Property(x => x.Shown).HasMaxLength(128);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<OwnPackageEntity>().WithMany().HasForeignKey(x => x.PackageId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PackageFeedEntity>(e =>
        {
            e.ToTable("package_feeds");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasMaxLength(300);
            e.Property(x => x.Manager).HasMaxLength(32);
            e.Property(x => x.Label).HasMaxLength(300);
            e.Property(x => x.Stamp).HasMaxLength(200);
            e.Property(x => x.Error).HasMaxLength(1000);
        });
        modelBuilder.Entity<PackageCatalogEntity>(e =>
        {
            e.ToTable("package_catalog");
            e.HasKey(x => new { x.Manager, x.PackageId });
            e.Property(x => x.Manager).HasMaxLength(32);
            e.Property(x => x.PackageId).HasMaxLength(256);
            e.Property(x => x.Name).HasMaxLength(300);
            e.Property(x => x.Publisher).HasMaxLength(200);
            e.Property(x => x.Moniker).HasMaxLength(200);
            e.Property(x => x.Tags).HasMaxLength(2000);
            e.Property(x => x.Commands).HasMaxLength(1000);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.Origin).HasMaxLength(500);
        });
        modelBuilder.Entity<PermissionGrantEntity>(e =>
        {
            e.ToTable("permission_grants", t => t.HasCheckConstraint("ck_permission_grants_principal",
                "(user_id IS NULL) <> (role_id IS NULL)"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Permission).HasMaxLength(64).IsRequired();
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.RoleId);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RoleEntity>().WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Cascade);
            // Kunde gelöscht = Rechte für diesen Kunden weg.
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PasskeyEntity>(e =>
        {
            e.ToTable("passkeys");
            e.HasKey(x => x.Id);
            e.Property(x => x.CredentialId).IsRequired();
            e.Property(x => x.PublicKey).IsRequired();
            e.Property(x => x.Name).HasMaxLength(100);
            e.HasIndex(x => x.CredentialId).IsUnique();
            e.HasOne<UserEntity>().WithMany(u => u.Passkeys).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<PasswordResetEntity>(e =>
        {
            e.ToTable("password_resets");
            e.HasKey(x => x.Id);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<LoginProviderEntity>(e =>
        {
            e.ToTable("login_providers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Template).HasMaxLength(16);
        });
        modelBuilder.Entity<LoginLinkEntity>(e =>
        {
            e.ToTable("login_links");
            e.HasKey(x => x.Id);
            e.Property(x => x.Subject).HasMaxLength(512);
            e.Property(x => x.Name).HasMaxLength(254);
            e.HasIndex(x => new { x.ProviderId, x.Subject }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.HasOne<LoginProviderEntity>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AiProviderEntity>(e =>
        {
            e.ToTable("ai_providers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Template).HasMaxLength(16);
        });
        modelBuilder.Entity<AiChatEntity>(e =>
        {
            e.ToTable("ai_chats");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(120);
            e.Property(x => x.Model).HasMaxLength(200);
            e.HasIndex(x => new { x.UserId, x.ActiveUtc });
            e.HasIndex(x => x.ActiveUtc);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AiProviderEntity>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<AiMessageEntity>(e =>
        {
            e.ToTable("ai_messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Role).HasMaxLength(16);
            e.Property(x => x.Model).HasMaxLength(200);
            e.HasIndex(x => new { x.ChatId, x.Id });
            e.HasOne<AiChatEntity>().WithMany().HasForeignKey(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AiFileEntity>(e =>
        {
            e.ToTable("ai_files");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Type).HasMaxLength(60);
            e.Property(x => x.Kind).HasMaxLength(8);
            e.HasIndex(x => x.MessageId);
            e.HasIndex(x => new { x.UserId, x.CreatedUtc });
            e.HasOne<AiChatEntity>().WithMany().HasForeignKey(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AiMessageEntity>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AiPromptEntity>(e =>
        {
            e.ToTable("ai_prompts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(8);
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.Text).HasMaxLength(8000);
            e.HasIndex(x => x.UserId);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AiScheduleEntity>(e =>
        {
            e.ToTable("ai_schedules");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(80);
            e.Property(x => x.Text).HasMaxLength(8000);
            e.Property(x => x.Model).HasMaxLength(200);
            e.Property(x => x.LastProblem).HasMaxLength(500);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.NextUtc);
            e.HasOne<UserEntity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AiUsageEntity>(e =>
        {
            e.ToTable("ai_usage");
            e.HasKey(x => new { x.UserId, x.Day, x.Provider, x.Model });
            e.Property(x => x.Provider).HasMaxLength(60);
            e.Property(x => x.Model).HasMaxLength(200);
            e.Property(x => x.Cost).HasPrecision(18, 6);
            e.HasIndex(x => x.Day);
        });
        modelBuilder.Entity<AuditChainEntity>(e =>
        {
            e.ToTable("audit_chain");
            e.HasKey(x => x.Seq);
            e.Property(x => x.Seq).ValueGeneratedNever();
            e.HasIndex(x => new { x.EntryId, x.Kind }).IsUnique();
            e.HasIndex(x => x.TimeUtc);
        });
        modelBuilder.Entity<AuditEntity>(e =>
        {
            e.ToTable("audit_log");
            e.HasKey(x => x.Id);
            // Nur was noch in die Kette muss, das sind immer wenige.
            e.HasIndex(x => x.Id, "ix_audit_log_unsealed").HasFilter("sealed < 2");
            e.Property(x => x.UserName).HasMaxLength(64);
            e.Property(x => x.Action).HasMaxLength(64);
            e.Property(x => x.Target).HasMaxLength(300);
            e.Property(x => x.Details).HasMaxLength(2000);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.Property(x => x.TargetType).HasMaxLength(16).HasDefaultValue("");
            e.Property(x => x.CustomerName).HasMaxLength(200).HasDefaultValue("");
            e.Property(x => x.Error).HasMaxLength(1000).HasDefaultValue("");
            e.Property(x => x.JobId).HasMaxLength(64);
            e.HasIndex(x => x.TimeUtc);
            e.HasIndex(x => x.AgentId);
            e.HasIndex(x => x.CustomerId);
        });
        modelBuilder.Entity<Errors.ServerErrorEntity>(e =>
        {
            e.ToTable("server_errors");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Fingerprint).HasMaxLength(64);
            e.Property(x => x.Source).HasMaxLength(16);
            e.Property(x => x.Method).HasMaxLength(16);
            e.Property(x => x.Address).HasMaxLength(300);
            e.Property(x => x.Exception).HasMaxLength(120);
            e.Property(x => x.Code).HasMaxLength(40);
            e.Property(x => x.Message).HasMaxLength(500);
            e.Property(x => x.Version).HasMaxLength(40);
            e.HasIndex(x => x.Fingerprint).IsUnique();
        });
        modelBuilder.Entity<IpBlockEntity>(e =>
        {
            e.ToTable("ip_blocks");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Address).HasMaxLength(253);
            e.Property(x => x.Note).HasMaxLength(200);
            e.Property(x => x.By).HasMaxLength(64);
            e.HasIndex(x => x.Address).IsUnique();
        });
        modelBuilder.Entity<ApiKeyEntity>(e =>
        {
            e.ToTable("api_keys");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Prefix).IsUnique();
            e.Property(x => x.Name).HasMaxLength(54);
            e.Property(x => x.Prefix).HasMaxLength(16);
            e.Property(x => x.AllowedIps).HasMaxLength(4000);
            e.Property(x => x.Language).HasMaxLength(16);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.Property(x => x.RevokedBy).HasMaxLength(64);
            e.Property(x => x.LastIp).HasMaxLength(64);
            // Eine Rolle, die noch ein Key benutzt, lässt sich nicht löschen.
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<McpClientEntity>(e =>
        {
            e.ToTable("mcp_clients");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ClientId).IsUnique();
            e.Property(x => x.ClientId).HasMaxLength(64);
            e.Property(x => x.Name).HasMaxLength(60);
            e.HasIndex(x => x.CreatedUtc);
        });
        modelBuilder.Entity<McpConnectionEntity>(e =>
        {
            e.ToTable("mcp_connections");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.Name).HasMaxLength(54);
            e.Property(x => x.Program).HasMaxLength(200);
            e.Property(x => x.ClientId).HasMaxLength(500);
            e.Property(x => x.Target).HasMaxLength(253);
            e.Property(x => x.LastIp).HasMaxLength(64);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<McpTokenEntity>(e =>
        {
            e.ToTable("mcp_tokens");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ExpiresUtc);
            e.HasOne(x => x.Connection).WithMany(x => x.Tokens).HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LoginAttemptEntity>(e =>
        {
            e.ToTable("login_attempts");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(64);
            e.Property(x => x.Ip).HasMaxLength(64);
            e.Property(x => x.Country).HasMaxLength(2);
            e.Property(x => x.Browser).HasMaxLength(64);
            e.Property(x => x.Result).HasMaxLength(16);
            e.Property(x => x.Details).HasMaxLength(500);
            e.HasIndex(x => x.AtUtc);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => x.Seen).HasFilter("NOT seen");
        });
        modelBuilder.Entity<WorkTimeEntity>(e =>
        {
            e.ToTable("work_times");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Type).HasMaxLength(16);
            e.Property(x => x.DeviceName).HasMaxLength(300);
            e.Property(x => x.CustomerName).HasMaxLength(200);
            e.Property(x => x.UserName).HasMaxLength(64);
            e.HasIndex(x => x.StartUtc);
            e.HasIndex(x => x.AgentId);
            e.HasIndex(x => x.CustomerId);
        });
        modelBuilder.Entity<AssignmentRuleEntity>(e =>
        {
            e.ToTable("assignment_rules");
            e.HasKey(x => x.Id);
            e.Property(x => x.InheritedTags).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Type).HasMaxLength(16).IsRequired();
            e.Property(x => x.FilterJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.RulesJson).HasColumnType("jsonb");
            e.Property(x => x.ExceptionsJson).HasColumnType("jsonb");
            e.Property(x => x.PilotJson).HasColumnType("jsonb");
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.HasIndex(x => x.Name);
        });
        modelBuilder.Entity<AssignmentVersionEntity>(e =>
        {
            e.ToTable("assignment_versions");
            e.HasKey(x => x.Id);
            e.Property(x => x.SavedBy).HasMaxLength(64);
            e.Property(x => x.Summary).HasMaxLength(1000);
            e.HasIndex(x => new { x.AssignmentId, x.SavedUtc });
            e.HasOne<AssignmentRuleEntity>().WithMany().HasForeignKey(x => x.AssignmentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CustomFieldEntity>(e =>
        {
            e.ToTable("custom_fields");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.TechName).HasMaxLength(64).IsRequired();
            e.Property(x => x.Targets).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.InheritTo).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.OptionColors).HasDefaultValueSql("'{}'::text[]");
            e.Property(x => x.Type).HasMaxLength(16).IsRequired();
            e.Property(x => x.ScriptWindows).HasDefaultValue("");
            e.Property(x => x.ScriptUnix).HasDefaultValue("");
            e.Property(x => x.Mask).HasMaxLength(300);
            e.Property(x => x.Description).HasMaxLength(500);
            e.Property(x => x.DefaultValue).HasMaxLength(10000);
            e.HasIndex(x => x.TechName).IsUnique();
            // Kategorie gelöscht = Felder ohne Kategorie („Standard“).
            e.HasOne<CustomFieldCategoryEntity>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<CustomFieldCategoryEntity>(e =>
        {
            e.ToTable("custom_field_categories");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });
        modelBuilder.Entity<CustomFieldValueEntity>(e =>
        {
            e.ToTable("custom_field_values");
            e.HasKey(x => new { x.FieldId, x.TargetId });
            e.Property(x => x.Value).HasMaxLength(10000).IsRequired();
            e.Property(x => x.UpdatedBy).HasMaxLength(200).HasDefaultValue("");
            e.Property(x => x.Scope).HasMaxLength(16).IsRequired();
            e.HasIndex(x => x.TargetId);
            // Feld gelöscht = Werte weg.
            e.HasOne<CustomFieldEntity>().WithMany().HasForeignKey(x => x.FieldId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CustomFieldChangeEntity>(e =>
        {
            e.ToTable("custom_field_changes");
            e.HasKey(x => x.Id);
            e.Property(x => x.By).HasMaxLength(200);
            e.HasIndex(x => new { x.TargetId, x.FieldId, x.Id });
            e.HasOne<CustomFieldEntity>().WithMany().HasForeignKey(x => x.FieldId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CustomFieldRunEntity>(e =>
        {
            e.ToTable("custom_field_runs");
            e.HasKey(x => new { x.FieldId, x.AgentId });
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.AgentId);
            e.HasOne<CustomFieldEntity>().WithMany().HasForeignKey(x => x.FieldId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VulnCveEntity>(e =>
        {
            e.ToTable("vuln_cves");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
        });
        modelBuilder.Entity<VulnRangeEntity>(e =>
        {
            e.ToTable("vuln_ranges");
            e.HasKey(x => x.Id);
            e.Property(x => x.From).HasColumnName("version_from");
            e.Property(x => x.To).HasColumnName("version_to");
            e.HasIndex(x => new { x.Product, x.Feed });
            e.HasIndex(x => new { x.Cve, x.Feed });
        });
        modelBuilder.Entity<VulnFeedEntity>(e =>
        {
            e.ToTable("vuln_feeds");
            e.HasKey(x => x.Id);
            e.Property(x => x.Key).HasMaxLength(64).IsRequired();
            e.Property(x => x.State).HasMaxLength(300);
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.Key).IsUnique();
        });
        modelBuilder.Entity<VulnExploitedEntity>(e =>
        {
            e.ToTable("vuln_exploited");
            e.HasKey(x => x.Cve);
            e.Property(x => x.Cve).ValueGeneratedNever();
        });
        modelBuilder.Entity<VulnEpssEntity>(e =>
        {
            e.ToTable("vuln_epss");
            e.HasKey(x => x.Cve);
            e.Property(x => x.Cve).ValueGeneratedNever();
        });
        modelBuilder.Entity<VulnEuvdEntity>(e =>
        {
            e.ToTable("vuln_euvd");
            e.HasKey(x => x.Cve);
            e.Property(x => x.Cve).ValueGeneratedNever();
        });
        modelBuilder.Entity<VulnProgramEntity>(e =>
        {
            e.ToTable("vuln_programs");
            e.Property(x => x.CheckState).HasMaxLength(16);
            e.Property(x => x.IgnoredBy).HasMaxLength(300);
            e.Property(x => x.IgnoredScope).HasMaxLength(64);
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.AgentId);
            e.Property(x => x.Group).HasColumnName("group_name");
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VulnFindingEntity>(e =>
        {
            e.ToTable("vuln_findings");
            e.HasKey(x => new { x.ProgramId, x.Cve });
            e.Property(x => x.Fixed).HasColumnName("fixed_version");
            e.Property(x => x.Last).HasColumnName("last_version");
            e.HasOne<VulnProgramEntity>().WithMany().HasForeignKey(x => x.ProgramId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VulnScanEntity>(e =>
        {
            e.ToTable("vuln_scans");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.AgentId).ValueGeneratedNever();
            e.Property(x => x.RequestedBy).HasMaxLength(64);
            e.Property(x => x.Error).HasMaxLength(500);
            e.Property(x => x.Unsupported).HasMaxLength(500);
            e.Property(x => x.FilesJson).HasColumnType("jsonb");
            e.HasOne<AgentEntity>().WithOne().HasForeignKey<VulnScanEntity>(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VulnHiddenEntity>(e =>
        {
            e.ToTable("vuln_hidden");
            e.HasKey(x => x.Id);
            e.Property(x => x.Group).HasColumnName("group_name");
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.HasIndex(x => new { x.Cve, x.Group });
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SiteEntity>().WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<HiddenCertificateEntity>(e =>
        {
            e.ToTable("hidden_certificates");
            e.HasKey(x => new { x.AgentId, x.Thumbprint });
            e.Property(x => x.Thumbprint).HasMaxLength(64);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.CreatedBy).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VulnHistoryEntity>(e =>
        {
            e.ToTable("vuln_history");
            e.HasKey(x => x.Id);
            e.Property(x => x.Group).HasColumnName("group_name");
            e.Property(x => x.Outcome).HasMaxLength(16);
            e.HasIndex(x => new { x.AgentId, x.GoneUtc });
            e.HasIndex(x => x.GoneUtc);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<VulnFixEntity>(e =>
        {
            e.ToTable("vuln_fixes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.RequestedBy).HasMaxLength(64);
            e.Property(x => x.ArgsJson).HasColumnType("jsonb");
            e.HasIndex(x => x.AgentId);
            e.HasOne<AgentEntity>().WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<Assignments.ScopeRuleEntity>(e =>
        {
            e.ToTable("scope_rules");
            e.HasKey(x => new { x.Kind, x.Scope, x.Target });
            e.Property(x => x.Kind).HasMaxLength(16);
            e.Property(x => x.Scope).HasMaxLength(16);
            e.Property(x => x.Json).HasColumnType("jsonb");
        });
        modelBuilder.Entity<DefenderStateEntity>(e =>
        {
            e.ToTable("defender_states");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.RuleKey).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithOne().HasForeignKey<DefenderStateEntity>(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<LocalGroupStateEntity>(e =>
        {
            e.ToTable("local_group_states");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.RuleKey).HasMaxLength(64);
            e.HasOne<AgentEntity>().WithOne().HasForeignKey<LocalGroupStateEntity>(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AdminAccountEntity>(e =>
        {
            e.ToTable("admin_accounts");
            e.HasKey(x => x.AgentId);
            e.Property(x => x.Account).HasMaxLength(64);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Identity).HasMaxLength(200);
            e.Property(x => x.KeptFor).HasMaxLength(64);
            e.Property(x => x.Access).HasMaxLength(100).HasDefaultValue("");
            e.HasOne<AgentEntity>().WithOne().HasForeignKey<AdminAccountEntity>(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<AdminPasswordEntity>(e =>
        {
            e.ToTable("admin_passwords");
            e.HasKey(x => x.Id);
            e.Property(x => x.Account).HasMaxLength(64);
            e.Property(x => x.State).HasMaxLength(16);
            e.HasIndex(x => x.AgentId);
            // Je Gerät gibt es höchstens ein geltendes und ein offenes Kennwort.
            e.HasIndex(x => new { x.AgentId, x.State }).IsUnique().HasFilter("state <> 'old' AND removed_utc IS NULL");
        });
        modelBuilder.Entity<AdminPasswordViewEntity>(e =>
        {
            e.ToTable("admin_password_views");
            e.HasKey(x => x.Id);
            e.Property(x => x.By).HasMaxLength(200);
            e.Property(x => x.Reason).HasMaxLength(200);
            e.HasIndex(x => x.PasswordId);
            e.HasOne<AdminPasswordEntity>().WithMany().HasForeignKey(x => x.PasswordId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ChatEntity>(e =>
        {
            e.ToTable("chats");
            e.HasKey(x => x.Id);
            e.Property(x => x.AccountKey).HasMaxLength(200);
            e.Property(x => x.Account).HasMaxLength(200);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.OwnerName).HasMaxLength(100);
            e.HasIndex(x => new { x.AgentId, x.AccountKey }).IsUnique();
            e.HasOne(x => x.Agent).WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<ChatMessageEntity>(e =>
        {
            e.ToTable("chat_messages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasMaxLength(8);
            e.Property(x => x.Author).HasMaxLength(100);
            e.Property(x => x.FileImage).HasMaxLength(20).HasDefaultValue("");
            e.HasIndex(x => x.FileId).IsUnique().HasFilter("file_id IS NOT NULL");
            e.HasIndex(x => new { x.ChatId, x.Id });
            e.HasIndex(x => x.AtUtc);
            e.HasIndex(x => new { x.ChatId, x.ClientId }).IsUnique();
            e.HasOne(x => x.Chat).WithMany().HasForeignKey(x => x.ChatId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<NoticeEntity>(e =>
        {
            e.ToTable("notices");
            e.HasKey(x => x.Id);
            e.Property(x => x.Author).HasMaxLength(100);
            e.Property(x => x.Title).HasMaxLength(100);
            e.Property(x => x.Text).HasMaxLength(1000);
            e.HasIndex(x => x.SentUtc);
            e.HasIndex(x => x.CustomerId);
            e.HasOne<CustomerEntity>().WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<NoticeRecipientEntity>(e =>
        {
            e.ToTable("notice_recipients");
            e.HasKey(x => x.Id);
            e.Property(x => x.AccountKey).HasMaxLength(200);
            e.Property(x => x.Account).HasMaxLength(200);
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.State).HasMaxLength(16);
            e.Property(x => x.Info).HasMaxLength(300);
            e.HasIndex(x => new { x.NoticeId, x.AgentId, x.AccountKey }).IsUnique();
            e.HasIndex(x => x.AgentId);
            e.HasOne(x => x.Notice).WithMany().HasForeignKey(x => x.NoticeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Agent).WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            // Ohne die Unterhaltung bleibt die Rückmeldung stehen.
            e.HasOne<ChatEntity>().WithMany().HasForeignKey(x => x.ChatId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<RemovedAgentEntity>(e =>
        {
            e.ToTable("removed_agents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Hostname).HasMaxLength(255);
            e.Property(x => x.Place).HasMaxLength(400);
            e.Property(x => x.RemovedBy).HasMaxLength(64);
        });
        modelBuilder.Entity<TagEntity>(e =>
        {
            e.ToTable("tags");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(200);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Color).HasMaxLength(7);
        });
        modelBuilder.Entity<DataProtectionKey>().ToTable("data_protection_keys");
    }
}
