# Nachgebildete Befehle für die Tests, siehe DhcpServer. Der Server hat eine eigene VM mit Kopie anderswo, eine Kopie von anderswo und eine ohne Replikation.
Import-Module Windows
function Vm($n, $name, $state) { [pscustomobject]@{ Id = [guid]"5e000000-0000-4000-8000-00000000000$n"; Name = $name; State = $state; Heartbeat = $(if ($state -eq 'Running') { 'OkApplicationsHealthy' } else { '' }); MemoryStartup = 4GB } }
$Vms = New-Object Collections.ArrayList; foreach ($x in (Vm 1 'VM-WAWI' 'Running'), (Vm 2 'VM-LAGER' 'Off'), (Vm 3 'VM-TEST' 'Running')) { [void]$Vms.Add($x) }
function Repl($vm, $mode, $state, $health) { [pscustomobject]@{ VMName = $vm.Name; VMId = $vm.Id; ReplicationMode = $mode; ReplicationState = $state; ReplicationHealth = $health; FrequencySec = 300; PrimaryServer = $(if ($mode -eq 'Primary') { 'srv1.firma.example' } else { 'srv2.firma.example' }); ReplicaServer = $(if ($mode -eq 'Primary') { 'srv2.firma.example' } else { 'srv1.firma.example' }); LastReplicationTime = (Get-Date).AddHours(-9); RecoveryHistory = 4 } }
$Repls = New-Object Collections.ArrayList; [void]$Repls.Add((Repl $Vms[0] 'Primary' 'Replicating' 'Critical')); [void]$Repls.Add((Repl $Vms[1] 'Replica' 'Replicating' 'Normal'))
$Server = [pscustomobject]@{ ReplicationEnabled = $true; AllowedAuthenticationType = 'Kerberos'; KerberosAuthenticationPort = 80; DefaultStorageLocation = '/tmp' }
function Find($name) { $r = $Repls | Where-Object VMName -eq $name; if (-not $r) { throw "Für $name gibt es keine Replikation." }; $r }
function Get-VM { [CmdletBinding()] param($Id, $Name) if ($Id) { $x = $Vms | Where-Object Id -eq $Id; if (-not $x) { throw 'Die VM gibt es nicht.' }; $x } elseif ($Name) { $Vms | Where-Object Name -eq $Name } else { $Vms.ToArray() } }
function Get-VMReplication { [CmdletBinding()] param($VMName) if ($VMName) { Find $VMName } else { $Repls.ToArray() } }
function Measure-VMReplication { [CmdletBinding()] param($VMName) [pscustomobject]@{ VMName = $VMName; PendingReplicationSize = 21GB; LastTestFailoverInitiatedTime = (Get-Date).AddDays(-240); ReplicationHealthDetails = $(if ($VMName -eq 'VM-WAWI') { @('Der Speicherplatz auf dem Replikatserver ist aufgebraucht.') }) } }
function Get-VMReplicationServer { $Server }
function Set-VMReplicationServer { [CmdletBinding()] param($ReplicationEnabled, $AllowedAuthenticationType, $KerberosAuthenticationPort, $ReplicationAllowedFromAnyServer, $DefaultStorageLocation, [bool]$Confirm) $Server.ReplicationEnabled = $ReplicationEnabled }
function Get-VMReplicationAuthorizationEntry { }
function New-VMReplicationAuthorizationEntry { [CmdletBinding()] param($AllowedPrimaryServer, $ReplicaStorageLocation, $TrustGroup) 1 }
function Set-VMReplicationAuthorizationEntry { [CmdletBinding()] param($AllowedPrimaryServer, $ReplicaStorageLocation) }
function Get-VMHardDiskDrive { [CmdletBinding()] param($VM) [pscustomobject]@{ Path = '/tmp/try.ps1' } }
function Get-VMNetworkAdapter { [CmdletBinding()] param($VM) [pscustomobject]@{ SwitchName = 'Extern' } }
filter Disconnect-VMNetworkAdapter { $_.SwitchName = $null }
function Test-VMReplicationConnection { [CmdletBinding()] param($ReplicaServerName, $ReplicaServerPort, $AuthenticationType) if ($ReplicaServerName -like 'weg*') { throw 'Der Server ist nicht erreichbar.' } }
function Enable-VMReplication { [CmdletBinding()] param($VMName, $ReplicaServerName, $ReplicaServerPort, $AuthenticationType, $ReplicationFrequencySec, $RecoveryHistory, $CompressionEnabled) [void]$Repls.Add((Repl (Get-VM -Name $VMName) 'Primary' 'ReadyForInitialReplication' 'Normal')) }
function Start-VMInitialReplication { [CmdletBinding()] param($VMName, $InitialReplicationStartTime) (Find $VMName).ReplicationState = 'InitialReplicationInProgress' }
function Suspend-VMReplication { [CmdletBinding()] param($VMName) (Find $VMName).ReplicationState = 'Suspended' }
function Resume-VMReplication { [CmdletBinding()] param($VMName, [switch]$Resynchronize) (Find $VMName).ReplicationState = 'Replicating' }
function Set-VMReplication { [CmdletBinding()] param($VMName, $ReplicationFrequencySec, $RecoveryHistory, [switch]$Reverse) $r = Find $VMName; if ($Reverse) { $r.ReplicationMode = 'Primary'; $r.ReplicationState = 'Replicating' } else { $r.FrequencySec = $ReplicationFrequencySec; $r.RecoveryHistory = $RecoveryHistory } }
function Remove-VMReplication { [CmdletBinding()] param($VMName) $Repls.Remove((Find $VMName)) }
function Start-VMFailover { [CmdletBinding()] param($VMName, [switch]$AsTest, [switch]$Prepare, [bool]$Confirm) $r = Find $VMName; if ($AsTest) { [void]$Vms.Add((Vm 9 "$VMName - Test" 'Off')) } elseif ($Prepare) { $r.ReplicationState = 'PreparedForFailover' } else { $r.ReplicationState = 'FailedOverWaitingCompletion' } }
function Stop-VMFailover { [CmdletBinding()] param($VMName, [bool]$Confirm) $t = $Vms | Where-Object Name -eq "$VMName - Test"; if ($t) { $Vms.Remove($t) } else { (Find $VMName).ReplicationState = 'Replicating' } }
function Start-VM { [CmdletBinding()] param($VM) $x = Get-VM -Id $VM.Id; $x.State = 'Running'; $x.Heartbeat = 'OkApplicationsUnknown' }
function Stop-VM { [CmdletBinding()] param($VM, [switch]$TurnOff, [switch]$Force, [bool]$Confirm) (Get-VM -Id $VM.Id).State = 'Off' }
Export-ModuleMember -Function *-VM*
