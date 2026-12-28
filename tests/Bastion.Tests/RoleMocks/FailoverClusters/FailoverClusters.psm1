# Nachgebildete Befehle für die Tests, siehe DhcpServer.
Import-Module Windows
$Nodes = @([pscustomobject]@{ Name = 'SRV1'; State = 'Up'; NodeWeight = 1; DynamicWeight = 1; DrainStatus = 'NotInitiated' }, [pscustomobject]@{ Name = 'SRV2'; State = 'Up'; NodeWeight = 1; DynamicWeight = 1; DrainStatus = 'NotInitiated' })
function ClGroup($name, $kind, $state, $node, $priority, $core) { [pscustomobject]@{ Name = $name; GroupType = $kind; State = $state; OwnerNode = $node; Priority = $priority; IsCoreGroup = $core } }
$Groups = @((ClGroup 'Clustergruppe' 'Cluster' 'Online' 'SRV1' 2000 $true), (ClGroup 'Verfügbarer Speicher' 'AvailableStorage' 'Online' 'SRV1' 2000 $true), (ClGroup 'VM-ERP' 'VirtualMachine' 'Failed' 'SRV2' 3000 $false), (ClGroup 'VM-FILE' 'VirtualMachine' 'Online' 'SRV1' 2000 $false), (ClGroup 'FS1' 'FileServer' 'Online' 'SRV1' 1000 $false))
function Res($name, $type, $group, $state) { [pscustomobject]@{ Name = $name; ResourceType = $type; OwnerGroup = $group; State = $state; OwnerNode = 'SRV1' } }
$Resources = @((Res 'Cluster-IP-Adresse' 'IP Address' 'Clustergruppe' 'Online'), (Res 'Dateifreigabezeuge' 'File Share Witness' 'Clustergruppe' 'Online'), (Res 'Datenträger 3' 'Physical Disk' 'FS1' 'Online'), (Res 'Virtueller Computer VM-ERP' 'Virtual Machine' 'VM-ERP' 'Failed'))
$Volumes = @(foreach ($i in 1, 2) { [pscustomobject]@{ Name = "CSV-0$i"; State = 'Online'; OwnerNode = "SRV$i"; SharedVolumeInfo = @([pscustomobject]@{ FriendlyVolumeName = "C:\ClusterStorage\Volume$i"; Partition = [pscustomobject]@{ Size = 4000GB; FreeSpace = $(if ($i -eq 1) { 1400GB } else { 500GB }) } }) } })
function Get-Cluster { [pscustomobject]@{ Name = 'CLUSTER1'; Domain = 'firma.example'; ClusterFunctionalLevel = 11; WitnessDynamicWeight = 1; S2DEnabled = 0; DynamicQuorum = 1 } }
function Get-ClusterNode { [CmdletBinding()] param($Name) if ($Name) { $n = $Nodes | Where-Object Name -eq $Name; if (-not $n) { throw "Den Knoten $Name gibt es nicht." }; $n } else { $Nodes } }
function Get-ClusterGroup { [CmdletBinding()] param($Name) if ($Name) { $g = $Groups | Where-Object Name -eq $Name; if (-not $g) { throw "Die Gruppe $Name gibt es nicht." }; $g } else { $Groups } }
function Get-ClusterResource { [CmdletBinding()] param($Name, $InputObject) if ($InputObject) { $Resources | Where-Object OwnerGroup -eq $InputObject.Name } elseif ($Name) { $Resources | Where-Object Name -eq $Name } else { $Resources } }
function Get-ClusterParameter { [CmdletBinding()] param($InputObject, $Name) [pscustomobject]@{ Name = $Name; Value = $(if ($Name -eq 'Address') { '192.0.2.50' } else { '\\DC1\Zeuge' }) } }
function Get-ClusterQuorum { [pscustomobject]@{ QuorumResource = $Resources[1]; QuorumType = 'Majority' } }
function Get-ClusterSharedVolume { [CmdletBinding()] param($Name) if ($Name) { $Volumes | Where-Object Name -eq $Name } else { $Volumes } }
function Get-ClusterSharedVolumeState { [pscustomobject]@{ Name = 'CSV-01'; Node = 'SRV1'; StateInfo = 'Direct' }; [pscustomobject]@{ Name = 'CSV-02'; Node = 'SRV1'; StateInfo = 'FileSystemRedirected'; FileSystemRedirectedIOReason = 'IncompatibleFileSystemFilter'; BlockRedirectedIOReason = '' } }
function Get-ClusterNetwork { [pscustomobject]@{ Name = 'Verwaltung'; State = 'Up'; Role = 'ClusterAndClient'; Address = '192.0.2.0'; AddressMask = '255.255.255.0' }; [pscustomobject]@{ Name = 'Livemigration'; State = 'Partitioned'; Role = 'Cluster'; Address = '198.51.100.0'; AddressMask = '255.255.255.0' } }
function Get-ClusterNetworkInterface { [pscustomobject]@{ Name = 'NIC1'; Node = 'SRV1'; Network = 'Verwaltung'; State = 'Up' }; [pscustomobject]@{ Name = 'NIC2'; Node = 'SRV2'; Network = 'Livemigration'; State = 'Failed' } }
function Start-ClusterGroup { [CmdletBinding()] param($InputObject, $Wait) $InputObject.State = 'Online' }
function Stop-ClusterGroup { [CmdletBinding()] param($InputObject, $Wait) $InputObject.State = 'Offline' }
function Move-ClusterGroup { [CmdletBinding()] param($InputObject, $Name, $Node) if (-not $InputObject) { $InputObject = Get-ClusterGroup -Name $Name }; $InputObject.OwnerNode = $(if ($Node) { $Node } else { 'SRV2' }) }
function Move-ClusterVirtualMachineRole { [CmdletBinding()] param($Name, $Node, [ValidateSet('Live', 'Quick', 'Shutdown', 'TurnOff')]$MigrationType) Move-ClusterGroup -Name $Name -Node $Node }
function Move-ClusterSharedVolume { [CmdletBinding()] param($InputObject, $Node) $InputObject.OwnerNode = $(if ($Node) { $Node } else { 'SRV2' }) }
function Suspend-ClusterNode { [CmdletBinding()] param($Name, [switch]$Drain, [switch]$Wait) $n = Get-ClusterNode -Name $Name; $n.State = 'Paused'; $n.DrainStatus = 'Completed'; foreach ($g in $Groups) { if ($g.OwnerNode -eq $Name -and $g.GroupType -ne 'AvailableStorage' -and -not ($env:BASTION_MOCK_STUCK -and $g.Name -eq 'FS1')) { $g.OwnerNode = ($Nodes | Where-Object Name -ne $Name).Name } } }
function Resume-ClusterNode { [CmdletBinding()] param($Name, [ValidateSet('Immediate', 'NoFailback', 'Policy')]$Failback) $n = Get-ClusterNode -Name $Name; $n.State = 'Up'; $n.DrainStatus = 'NotInitiated' }
Export-ModuleMember -Function *-Cluster*
