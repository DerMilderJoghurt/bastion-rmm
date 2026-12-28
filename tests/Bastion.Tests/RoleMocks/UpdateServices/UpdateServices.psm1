# Nachgebildete Befehle für die Tests, siehe DhcpServer. WSUS gibt Objekte aus .NET heraus, hier stehen nur die benutzten Teile.
Import-Module Windows
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Linq;
namespace Microsoft.UpdateServices.Administration {
  public class UpdateScope { public string ApprovedStates { get; set; } public string IncludedInstallationStates { get; set; } }
  public class ComputerTargetScope { public bool IncludeDownstreamComputerTargets { get; set; } }
  public class CleanupScope { public bool DeclineSupersededUpdates { get; set; } public bool DeclineExpiredUpdates { get; set; } public bool CleanupObsoleteUpdates { get; set; } public bool CompressUpdates { get; set; } public bool CleanupObsoleteComputers { get; set; } public bool CleanupUnneededContentFiles { get; set; } }
  public class UpdateRevisionId { public Guid UpdateId; public int RevisionNumber; public UpdateRevisionId(Guid id, int n) { UpdateId = id; RevisionNumber = n; } }
  public class Group { public Guid Id { get; set; } public string Name { get; set; } public List<Computer> Has = new(); public Group GetParentTargetGroup() => Name == "Pilot" ? Server.One.Groups[0] : throw new InvalidOperationException(); public void AddComputerTarget(Computer c) => Has.Add(c); public void RemoveComputerTarget(Computer c) => Has.Remove(c); public void Delete() => Server.One.Groups.Remove(this); }
  public class Computer { public string Id { get; set; } public string FullDomainName { get; set; } public string OSDescription => "Windows 11 Pro"; public string IPAddress => "192.0.2.31"; public string Make => "Beispiel"; public string Model => "PC"; public DateTime LastReportedStatusTime { get; set; }
    public IEnumerable<Guid> ComputerTargetGroupIds => Server.One.Groups.Where(g => g.Has.Contains(this)).Select(g => g.Id); public Group[] GetComputerTargetGroups() => Server.One.Groups.Where(g => g.Has.Contains(this)).ToArray(); public void Delete() => Server.One.Computers.Remove(this); }
  public class Summary { public string ComputerTargetId { get; set; } public Guid UpdateId { get; set; } public int InstalledCount { get; set; } public int NotApplicableCount { get; set; } public int InstalledPendingRebootCount { get; set; } public int NotInstalledCount { get; set; } public int DownloadedCount { get; set; } public int FailedCount { get; set; } }
  public class Approval { public string Action => "Install"; public Guid ComputerTargetGroupId { get; set; } }
  public class Update { public UpdateRevisionId Id { get; set; } public string Title { get; set; } public string[] KnowledgebaseArticles => new[] { "5099901" }; public string UpdateClassificationTitle => "Sicherheitsupdates"; public string[] ProductTitles => new[] { "Windows 11" }; public DateTime CreationDate => new(2026, 12, 8); public string MsrcSeverity => "Critical"; public bool IsApproved => For.Count > 0; public bool Declined; public List<Approval> For = new();
    public bool RequiresLicenseAgreementAcceptance { get; set; } = true; public void AcceptLicenseAgreement() => RequiresLicenseAgreementAcceptance = false; public Approval[] GetUpdateApprovals() => For.ToArray(); public void Decline() => Declined = true;
    public void Approve(string action, Group g) { if (RequiresLicenseAgreementAcceptance) throw new InvalidOperationException("Lizenz"); For.Add(new Approval { ComputerTargetGroupId = g.Id }); } public void Approve(string action, Group g, DateTime until) => Approve(action, g); }
  public class Sync { public Guid Id { get; } = Guid.NewGuid(); public DateTime StartTime { get; set; } public DateTime EndTime => StartTime.AddMinutes(4); public string Result { get; set; } public string Error { get; set; } = "NotApplicable"; public string ErrorText => ""; public bool StartedManually => false; }
  public class Subscription { public bool SynchronizeAutomatically { get; set; } = true; public TimeSpan SynchronizeAutomaticallyTimeOfDay { get; set; } = TimeSpan.FromHours(2); public int NumberOfSynchronizationsPerDay { get; set; } = 1; public bool Running; public string GetSynchronizationStatus() => Running ? "Running" : "NotProcessing"; public void StartSynchronization() => Running = true; public void Save() { } public Sync[] GetSynchronizationHistory() => new[] { new Sync { StartTime = DateTime.UtcNow.AddHours(-20), Result = "Failed", Error = "WebException" }, new Sync { StartTime = DateTime.UtcNow.AddHours(-44), Result = "Succeeded" } }; }
  public class CleanupResults { public long DiskSpaceFreed { get; set; } public int SupersededUpdatesDeclined { get; set; } public int ExpiredUpdatesDeclined { get; set; } public int ObsoleteUpdatesDeleted { get; set; } public int ObsoleteComputersDeleted { get; set; } }
  public class Cleaner { public CleanupResults PerformCleanup(CleanupScope s) => new CleanupResults { DiskSpaceFreed = s.CleanupUnneededContentFiles ? 65498251264 : 0, SupersededUpdatesDeclined = s.DeclineSupersededUpdates ? 214 : 0, ObsoleteUpdatesDeleted = s.CleanupObsoleteUpdates ? 31 : 0, ObsoleteComputersDeleted = s.CleanupObsoleteComputers ? 2 : 0 }; }
  public class Server {
    public static Server One = new(); public List<Group> Groups = new(); public List<Computer> Computers = new(); public List<Update> Updates = new(); public Subscription Sub = new();
    public string Version => "10.0.20348.2849"; public int PortNumber => 8531; public bool UseSecureConnection => true;
    static Guid G(int n) => new Guid(n, 0, 0, new byte[8]);
    public Server() {
      Groups.Add(new Group { Id = new Guid("a0a08746-4dbe-4a37-9adf-9e7652c0b421"), Name = "Alle Computer" }); Groups.Add(new Group { Id = new Guid("b73ca6ed-5727-47f3-84de-015e03f6a88a"), Name = "Nicht zugewiesene Computer" }); Groups.Add(new Group { Id = G(1), Name = "Pilot" });
      Computers.Add(new Computer { Id = "c1", FullDomainName = "pc-01.firma.example", LastReportedStatusTime = DateTime.UtcNow.AddHours(-1) }); Computers.Add(new Computer { Id = "c2", FullDomainName = "pc-02.firma.example", LastReportedStatusTime = DateTime.UtcNow.AddDays(-9) });
      foreach (var c in Computers) Groups[0].Has.Add(c); Groups[2].Has.Add(Computers[0]); Groups[1].Has.Add(Computers[1]);
      Updates.Add(new Update { Id = new UpdateRevisionId(G(100), 201), Title = "Kumulatives Update für Windows 11" }); Updates.Add(new Update { Id = new UpdateRevisionId(G(101), 200), Title = "Zweites Update" }); Updates[1].For.Add(new Approval { ComputerTargetGroupId = G(1) });
    }
    public object GetConfiguration() => new { SyncFromMicrosoftUpdate = true, UpstreamWsusServerName = "", IsReplicaServer = false, HostBinariesOnMicrosoftUpdate = false, LocalContentCachePath = System.IO.Path.GetTempPath(), TargetingMode = "Server" };
    public object GetStatus() => new { UpdatesWithStaleUpdateApprovalsCount = 214, ExpiredUpdateCount = 3, CriticalOrSecurityUpdatesNotApprovedForInstallCount = 4, UpdateCount = 9000, ComputersUpToDateCount = 1, ComputerTargetsWithUpdateErrorsCount = 1, ComputerTargetCount = 2 };
    public object GetDatabaseConfiguration() => new { IsUsingWindowsInternalDatabase = true, ServerName = "" };
    public Subscription GetSubscription() => Sub; public object[] GetInstallApprovalRules() => new object[] { new { Enabled = true, Name = "Definitionen" }, new { Enabled = false, Name = "Aus" } };
    public Group[] GetComputerTargetGroups() => Groups.ToArray(); public Group GetComputerTargetGroup(Guid id) => Groups.First(g => g.Id == id); public Group CreateComputerTargetGroup(string name) { var g = new Group { Id = Guid.NewGuid(), Name = name }; Groups.Add(g); return g; }
    public Computer[] GetComputerTargets(ComputerTargetScope s) => Computers.ToArray(); public Computer GetComputerTarget(string id) => Computers.First(c => c.Id == id);
    public Summary[] GetSummariesPerComputerTarget(UpdateScope u, ComputerTargetScope c) => Computers.Select((x, i) => new Summary { ComputerTargetId = x.Id, InstalledCount = 80, NotApplicableCount = 18, NotInstalledCount = i == 0 ? 1 : 0, FailedCount = i == 0 ? 1 : 0 }).ToArray();
    IEnumerable<Update> In(UpdateScope u) => Updates.Where(x => !x.Declined && x.IsApproved != (u.ApprovedStates == "NotApproved"));
    public Update[] GetUpdates(UpdateScope u) => In(u).ToArray(); public Summary[] GetSummariesPerUpdate(UpdateScope u, ComputerTargetScope c) => In(u).Select(x => new Summary { UpdateId = x.Id.UpdateId, NotInstalledCount = 11, FailedCount = 1, InstalledCount = 2 }).ToArray();
    public Update GetUpdate(UpdateRevisionId id) => Updates.First(u => u.Id.UpdateId == id.UpdateId); public Cleaner GetCleanupManager() => new();
  }
}
'@
function Get-WsusServer { [Microsoft.UpdateServices.Administration.Server]::One }
Export-ModuleMember -Function Get-WsusServer
