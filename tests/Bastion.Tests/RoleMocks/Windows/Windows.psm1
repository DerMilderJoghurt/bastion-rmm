# Teile von Windows, die es unter Linux nicht gibt: CIM, Dienste, Aufgaben, Ereignisse. Der Stand liegt nur im Speicher.
$vol = '\\?\Volume{11111111-2222-3333-4444-555555555555}\'
$repl = 'aaaaaaaa-0000-0000-0000-000000000001'; $group = 'bbbbbbbb-0000-0000-0000-000000000001'
if (-not $global:BastionPrinters) { $global:BastionPrinters = @(
  [pscustomobject]@{ Name = 'Büro 1. OG'; DriverName = 'Universal PCL6'; PortName = 'IP_192.0.2.20'; Shared = $true; ShareName = 'Buero'; Location = 'Flur'; Comment = ''; PrinterState = 0; PrinterStatus = 3; DetectedErrorState = 0; WorkOffline = $false }
  [pscustomobject]@{ Name = 'Etiketten'; DriverName = 'Universal PCL6'; PortName = 'LPT1:'; Shared = $false; ShareName = ''; Location = ''; Comment = ''; PrinterState = 1; PrinterStatus = 3; DetectedErrorState = 4; WorkOffline = $false }) }
if ($null -eq $global:BastionJobs) { $global:BastionJobs = @(
  [pscustomobject]@{ Name = 'Büro 1. OG, 12'; JobId = [uint32]12; Document = "Lieferscheine.pdf`0"; Owner = 'm.beispiel'; TotalPages = 24; Size = 48000000; TimeSubmitted = (Get-Date).AddHours(-3); StatusMask = 16; HostPrintQueue = '\\PC-02' }
  [pscustomobject]@{ Name = 'Büro 1. OG, 13'; JobId = [uint32]13; Document = 'Rechnung'; Owner = 'k.probe'; TotalPages = 2; Size = 300000; TimeSubmitted = (Get-Date).AddHours(-2); StatusMask = 0; HostPrintQueue = '\\PC-03' }) }
$W = @{ shadows = New-Object Collections.ArrayList; task = $null; drain = 0 }
[void]$W.shadows.Add([pscustomobject]@{ ID = '{s1}'; VolumeName = $vol; InstallDate = (Get-Date).AddDays(-3); ClientAccessible = $true; Class = 'Win32_ShadowCopy' })
[void]$W.shadows.Add([pscustomobject]@{ ID = '{s2}'; VolumeName = $vol; InstallDate = (Get-Date).AddDays(-1); ClientAccessible = $false; Class = 'Win32_ShadowCopy' })
$terminal = [pscustomobject]@{ Logons = 0; SessionBrokerDrainMode = 0; LicensingType = 5; Class = 'Terminal' }
function Get-CimInstance {
  [CmdletBinding()] param([Parameter(Position = 0)]$ClassName, $Namespace, $Filter, $ComputerName, $OperationTimeoutSec)
  switch ($ClassName) {
    'Win32_Volume' { [pscustomobject]@{ DeviceID = $vol; DriveLetter = 'D:'; Name = 'D:\'; Label = 'Daten'; Capacity = [uint64]2TB; FreeSpace = [uint64]140GB; FileSystem = 'NTFS' }; [pscustomobject]@{ DeviceID = '\\?\Volume{99999999-2222-3333-4444-555555555555}\'; DriveLetter = $null; Name = '\\?\Volume{99999999-2222-3333-4444-555555555555}\'; Label = 'System-reserviert'; Capacity = [uint64]100MB; FreeSpace = [uint64]60MB; FileSystem = 'NTFS' } }
    'Win32_ShadowCopy' { $W.shadows.ToArray() }
    'Win32_ShadowStorage' { [pscustomobject]@{ Volume = [pscustomobject]@{ DeviceID = $vol }; UsedSpace = [uint64]12GB; MaxSpace = [uint64]20GB } }
    'Win32_UserAccount' { [pscustomobject]@{ Disabled = $true } }
    'Win32_Printer' { $global:BastionPrinters } 'Win32_PrintJob' { $global:BastionJobs }
    'Win32_OperatingSystem' { [pscustomobject]@{ TotalVisibleMemorySize = 67108864; FreePhysicalMemory = 14680064 } } 'Win32_Processor' { [pscustomobject]@{ LoadPercentage = 34 } }
    'Win32_TerminalServiceSetting' { $terminal } 'Win32_TSGeneralSetting' { [pscustomobject]@{ SSLCertificateSHA1Hash = 'ABC' } }
    'DfsrReplicatedFolderConfig' { [pscustomobject]@{ ReplicatedFolderGuid = $repl; ReplicationGroupGuid = $group; ReplicatedFolderName = 'Daten'; RootPath = 'D:\Daten'; Enabled = $true; StagingSizeInMb = 4096 } }
    'DfsrReplicatedFolderInfo' { [pscustomobject]@{ ReplicatedFolderGuid = $repl; State = 4; CurrentStageSizeInMb = 3700; CurrentConflictSizeInMb = 12; Class = 'Info' } }
    'DfsrReplicationGroupConfig' { [pscustomobject]@{ ReplicationGroupGuid = $group; ReplicationGroupName = 'Standorte' } }
    'DfsrConnectionConfig' { foreach ($i in 1, 2) { [pscustomobject]@{ ReplicationGroupGuid = $group; PartnerName = 'SRV2' } } }
    'DfsrSyncInfo' { [pscustomobject]@{ ReplicationGroupGuid = $group; EndTime = (Get-Date).AddMinutes(-9) } }
    'DfsrVolumeConfig' { [pscustomobject]@{ VolumePath = '\\.\D:'; VolumeGuid = '11111111-2222-3333-4444-555555555555'; Class = 'Volume' } }
    default { throw "Diese Klasse fehlt im Nachbau: $ClassName" }
  }
}
function Invoke-CimMethod {
  [CmdletBinding()] param([Parameter(Position = 0)]$ClassName, $Namespace, $InputObject, $MethodName, $Arguments)
  switch ($MethodName) {
    'Create' { [void]$W.shadows.Add([pscustomobject]@{ ID = '{neu}'; VolumeName = $Arguments.Volume; InstallDate = (Get-Date); ClientAccessible = $true; Class = 'Win32_ShadowCopy' }) }
    'Pause' { if ($InputObject.JobId) { $InputObject.StatusMask = 1 } else { $InputObject.PrinterState = 1 } }
    'Resume' { if ($InputObject.JobId) { $InputObject.StatusMask = 0 } else { $InputObject.PrinterState = 0 } }
    'CancelAllJobs' { $global:BastionJobs = @($global:BastionJobs | Where-Object { -not ([string]$_.Name).StartsWith($InputObject.Name) }) }
    'GetSpecifiedLicenseServerList' { return [pscustomobject]@{ ReturnValue = 0; SpecifiedLSList = @() } } 'GetGracePeriodDays' { return [pscustomobject]@{ ReturnValue = 0; DaysLeft = [uint32]12 } }
    'GetVersionVector' { return [pscustomobject]@{ ReturnValue = 0; VersionVector = 'vektor' } } 'GetOutboundBacklogFileCount' { return [pscustomobject]@{ ReturnValue = 0; BacklogFileCount = [uint32]1284 } }
  }
  [pscustomobject]@{ ReturnValue = 0 }
}
function Remove-CimInstance { [CmdletBinding()] param([Parameter(ValueFromPipeline)]$InputObject) process { $W.shadows.Remove($InputObject) } }
function Get-Service { [CmdletBinding()] param($Name) if ($Name -in 'DFSR', 'Spooler', 'Tssdis', 'CertSvc', 'WsusService', 'ClusSvc', 'vmms') { $o = [pscustomobject]@{ Name = $Name; Status = 'Running' }; $o | Add-Member ScriptMethod WaitForStatus { } -PassThru } elseif ($ErrorActionPreference -ne 'SilentlyContinue') { throw "Den Dienst $Name gibt es nicht." } }
function Stop-Service { [CmdletBinding()] param($Name, [switch]$Force) } function Start-Service { [CmdletBinding()] param($Name) }
function Get-WinEvent { [CmdletBinding()] param($FilterHashtable, $ListLog, $MaxEvents) if ($ListLog) { return [pscustomobject]@{ IsEnabled = $false } }
  if ("$($FilterHashtable.LogName)" -match 'Clustering') { return }; if ("$($FilterHashtable.ProviderName)" -match 'Clustering') { return [pscustomobject]@{ Id = 1205; Level = 2; LogName = 'System'; RecordId = 7; TimeCreated = (Get-Date).AddHours(-3); Message = "Der Clusterdienst konnte die Rolle VM-ERP nicht online schalten.`nMehr dazu im Protokoll." } }
  [pscustomobject]@{ Id = 2213; TimeCreated = (Get-Date).AddDays(-2); Message = "Angehalten auf Volume $vol" } }
function Get-ScheduledTask { [CmdletBinding()] param($TaskName) if (-not $W.task) { throw 'Die Aufgabe gibt es nicht.' }; $W.task }
function New-ScheduledTaskTrigger { [CmdletBinding()] param([switch]$Daily, [switch]$Weekly, [switch]$Once, [switch]$AtStartup, $DaysOfWeek, $At) [pscustomobject]@{ StartBoundary = $(if ($At) { $At.ToString('s') }); DaysOfWeek = $(if ($Weekly) { 62 }); EndBoundary = '' } }
function New-ScheduledTaskAction { [CmdletBinding()] param($Execute, $Argument, $WorkingDirectory) $Argument } function New-ScheduledTaskPrincipal { [CmdletBinding()] param($UserId, $RunLevel) $UserId }
function New-ScheduledTaskSettingsSet { [CmdletBinding()] param([switch]$StartWhenAvailable, [switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries, $DeleteExpiredTaskAfter) 1 }
function Register-ScheduledTask { [CmdletBinding()] param($TaskName, $Action, $Trigger, $Principal, $Settings, [switch]$Force) $W.task = [pscustomobject]@{ TaskName = $TaskName; State = 'Ready'; Triggers = @($Trigger) } }
function Unregister-ScheduledTask { [CmdletBinding(SupportsShouldProcess)] param($TaskName) $W.task = $null }
function global:shutdown.exe { $global:LASTEXITCODE = 0 }
function Enable-NetFirewallRule { [CmdletBinding()] param($Name) } function New-NetFirewallRule { [CmdletBinding()] param($Name, $DisplayName, $Direction, $Protocol, $LocalPort, $Action) 1 } function Get-NetFirewallRule { [CmdletBinding()] param($Name) throw 'Die Regel gibt es nicht.' }
function global:vssadmin.exe { $global:LASTEXITCODE = 0; 'Erledigt' }
function global:change.exe { $global:LASTEXITCODE = 0; $terminal.SessionBrokerDrainMode = $(switch ($args[1]) { '/drain' { 2 } '/drainuntilrestart' { 1 } default { 0 } }) }

# Zertifizierungsstelle
$C = @(
  @{ RequestID = 1; 'Request.Disposition' = 20; CommonName = 'intranet.firma.example'; SerialNumber = '5a00001c0f3f'; CertificateTemplate = '1.2.3.1'; 'Request.RequesterName' = 'FIRMA\admin.web'; NotBefore = (Get-Date).AddDays(-700); NotAfter = (Get-Date).AddDays(14.5) }
  @{ RequestID = 2; 'Request.Disposition' = 20; CommonName = 'pc-01.firma.example'; SerialNumber = 'a00001d07'; CertificateTemplate = 'Machine'; 'Request.RequesterName' = 'FIRMA\PC-01$'; NotBefore = (Get-Date).AddDays(-300); NotAfter = (Get-Date).AddDays(22.5) }
  @{ RequestID = 3; 'Request.Disposition' = 21; CommonName = 'alt'; SerialNumber = '5a03'; CertificateTemplate = 'Machine'; 'Request.RequesterName' = 'FIRMA\alt'; NotAfter = (Get-Date).AddDays(100); 'Request.RevokedWhen' = (Get-Date).AddDays(-2); 'Request.RevokedReason' = 6 }
  @{ RequestID = 1184; 'Request.Disposition' = 9; 'Request.CommonName' = '*.firma.example'; CertificateTemplate = '1.2.3.1'; 'Request.RequesterName' = 'FIRMA\k.probe'; 'Request.SubmittedWhen' = (Get-Date).AddHours(-9) })
function View {
  $view = [pscustomobject]@{ Columns = New-Object Collections.ArrayList; Disposition = 0 }
  $view | Add-Member ScriptMethod OpenConnection { param($c) } ; $view | Add-Member ScriptMethod SetResultColumnCount { param($n) }; $view | Add-Member ScriptMethod GetColumnIndex { param($s, $n) $n }
  $view | Add-Member ScriptMethod SetResultColumn { param($n) [void]$this.Columns.Add($n) }; $view | Add-Member ScriptMethod SetRestriction { param($c, $seek, $sort, $value) if ($c -eq 'Request.Disposition') { $this.Disposition = $value } }
  $view | Add-Member ScriptMethod OpenView {
    $want = $this.Disposition; $line = [pscustomobject]@{ Rows = @($C | Where-Object { $_['Request.Disposition'] -eq $want }); At = -1; Columns = $this.Columns }
    $line | Add-Member ScriptMethod Next { $this.At++; if ($this.At -lt $this.Rows.Count) { $this.At } else { -1 } }
    $line | Add-Member ScriptMethod EnumCertViewColumn { $cell = [pscustomobject]@{ Row = $this.Rows[$this.At]; Columns = $this.Columns; At = -1 }; $cell | Add-Member ScriptMethod Next { $this.At++; if ($this.At -lt $this.Columns.Count) { $this.At } else { -1 } }; $cell | Add-Member ScriptMethod GetValue { param($f) $this.Row[$this.Columns[$this.At]] }; $cell }
    $line
  }
  $view
}
$Real = Get-Command Microsoft.PowerShell.Utility\New-Object
function New-Object {
  [CmdletBinding()] param([Parameter(Position = 0)][string]$TypeName, [Parameter(Position = 1)][object[]]$ArgumentList, [string]$ComObject)
  if ($ComObject) { return View }
  if ($TypeName -eq 'DirectoryServices.DirectoryEntry') { return [pscustomobject]@{ Properties = @{ configurationNamingContext = @('CN=Configuration,DC=firma,DC=example') } } }
  if ($TypeName -eq 'DirectoryServices.DirectorySearcher') {
    $s = [pscustomobject]@{ Filter = ''; PageSize = 0; SecurityMasks = ''; PropertiesToLoad = [Collections.ArrayList]@() }
    $s | Add-Member ScriptMethod FindAll {
      $year = [BitConverter]::GetBytes([long](-365 * 864e9))
      [pscustomobject]@{ Properties = @{ cn = @('WebserverAlt'); displayname = @('Webserver alt'); pkiextendedkeyusage = @('1.3.6.1.5.5.7.3.1', '1.3.6.1.5.5.7.3.2'); pkiexpirationperiod = @(, [BitConverter]::GetBytes([long](-730 * 864e9))); 'mspki-certificate-name-flag' = @(1); 'mspki-enrollment-flag' = @(0); 'mspki-ra-signature' = @(0); 'mspki-cert-template-oid' = @('1.2.3.1'); ntsecuritydescriptor = @('niedrig') } }
      [pscustomobject]@{ Properties = @{ cn = @('Machine'); displayname = @('Computer'); pkiextendedkeyusage = @('1.3.6.1.5.5.7.3.2'); pkiexpirationperiod = @(, $year); 'mspki-certificate-name-flag' = @(0x18000000); 'mspki-enrollment-flag' = @(0x20); 'mspki-ra-signature' = @(0); 'mspki-cert-template-oid' = @(); ntsecuritydescriptor = @('auto') } }
      [pscustomobject]@{ Properties = @{ cn = @('User'); displayname = @('Benutzer'); pkiextendedkeyusage = @('1.3.6.1.5.5.7.3.4'); pkiexpirationperiod = @(, $year); 'mspki-certificate-name-flag' = @(0); 'mspki-enrollment-flag' = @(0); 'mspki-ra-signature' = @(0); 'mspki-cert-template-oid' = @(); ntsecuritydescriptor = @() } }
    }
    return $s
  }
  if ($TypeName -eq 'DirectoryServices.ActiveDirectorySecurity') {
    $d = [pscustomobject]@{ Kind = '' }; $d | Add-Member ScriptMethod SetSecurityDescriptorBinaryForm { param($x) $this.Kind = $x }
    $d | Add-Member ScriptMethod GetAccessRules { param($a, $b, $c) foreach ($g in @('0e10c968-78fb-11d2-90d4-00c04f79dc55') + $(if ($this.Kind -eq 'auto') { 'a05b8cc2-17bc-4802-a710-e7c15ab866a2' })) { if ($g) { [pscustomobject]@{ AccessControlType = 'Allow'; IdentityReference = [pscustomobject]@{ Value = 'S-1-5-21-1-2-3-513' }; ActiveDirectoryRights = 0x100; ObjectType = $g } } } }
    return $d
  }
  if ($null -ne $ArgumentList) { & $Real -TypeName $TypeName -ArgumentList $ArgumentList } else { & $Real -TypeName $TypeName }
}
function global:certutil.exe { $global:LASTEXITCODE = 0; $id = $args[-1]; if ($args -contains '-deny' -and $id -eq '99') { $global:LASTEXITCODE = 1; 'CertUtil: Die Anfrage gibt es nicht.' } }
function Get-ItemProperty {
  [CmdletBinding()] param([Parameter(Position = 0)]$Path, $LiteralPath, [string[]]$Name)
  $p = if ($LiteralPath) { $LiteralPath } else { $Path }
  if ($p -like '*CertSvc\Configuration') { return [pscustomobject]@{ Active = 'Firma CA' } }
  if ($p -like '*CertSvc\Configuration\Firma CA') { return [pscustomobject]@{ CAType = 0; CACertHash = @('ab cd'); CRLPublicationURLs = @('1:C:\Windows\x.crl', '6:http://pki.firma.example/ca.crl') } }
  throw "Den Schlüssel $p gibt es nicht."
}
Export-ModuleMember -Function *
