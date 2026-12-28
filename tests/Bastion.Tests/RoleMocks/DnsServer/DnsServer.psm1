# Nachgebildete Befehle für die Tests: gleiche Namen und Felder wie im Modul DnsServer von Windows Server, der Stand liegt nur im Speicher.
$S = @{ zones = New-Object Collections.ArrayList; records = New-Object Collections.ArrayList; forwarders = New-Object Collections.ArrayList; aging = @{}; scavenging = $false }
function Zone($name, $type, $ds, $reverse, $masters) { [void]$S.zones.Add([pscustomobject]@{ ZoneName = $name; ZoneType = $type; IsAutoCreated = $false; IsDsIntegrated = $ds; IsReverseLookupZone = $reverse; IsPaused = $false; IsShutdown = $false; DynamicUpdate = 'Secure'; ReplicationScope = $(if ($ds) { 'Domain' } else { 'None' }); MasterServers = $masters }) }
function Record($zone, $name, $type, $data, $time) { [void]$S.records.Add([pscustomobject]@{ Zone = $zone; HostName = $name; RecordType = $type; TimeToLive = [timespan]::FromSeconds(1200); TimeStamp = $time; RecordData = [pscustomobject]$data }) }
[void]$S.zones.Add([pscustomobject]@{ ZoneName = '0.in-addr.arpa'; ZoneType = 'Primary'; IsAutoCreated = $true })
Zone 'firma.example' 'Primary' $true $false $null
Zone '2.0.192.in-addr.arpa' 'Primary' $true $true $null
Zone 'partner.example' 'Forwarder' $false $false @([Net.IPAddress]'203.0.113.5')
$S.aging['firma.example'] = $true
Record 'firma.example' '@' 'SOA' @{ PrimaryServer = 'dc1.firma.example.' } $null
Record 'firma.example' '@' 'A' @{ IPv4Address = [Net.IPAddress]'192.0.2.10' } (Get-Date)
Record 'firma.example' '_ldap._tcp' 'SRV' @{ DomainName = 'dc1.firma.example.'; Priority = 0; Weight = 100; Port = 389 } (Get-Date)
Record 'firma.example' 'www' 'A' @{ IPv4Address = [Net.IPAddress]'192.0.2.80' } $null
Record 'firma.example' 'pc-alt' 'A' @{ IPv4Address = [Net.IPAddress]'192.0.2.99' } (Get-Date).AddDays(-60)
Record 'firma.example' '@' 'MX' @{ MailExchange = 'mail.firma.example.'; Preference = 10 } $null
Record 'firma.example' 'text' 'TXT' @{ DescriptiveText = 'a|b|c' } $null
[void]$S.forwarders.Add([Net.IPAddress]'203.0.113.1')

function Get-DnsServerZone { [CmdletBinding()] param($Name) $r = @($S.zones | Where-Object { -not $Name -or $_.ZoneName -eq $Name }); if ($Name -and -not $r.Count) { Write-Error "Zone $Name fehlt" } else { $r } }
function Get-DnsServerZoneAging { [CmdletBinding()] param($Name) [pscustomobject]@{ AgingEnabled = [bool]$S.aging[$Name]; RefreshInterval = [timespan]::FromDays(7); NoRefreshInterval = [timespan]::FromDays(7) } }
function Set-DnsServerZoneAging { [CmdletBinding()] param($Name, $Aging, $RefreshInterval, $NoRefreshInterval) $S.aging[$Name] = $Aging }
function Get-DnsServerScavenging { [pscustomobject]@{ ScavengingState = $S.scavenging; ScavengingInterval = [timespan]::FromDays(7); LastScavengeTime = $null } }
function Set-DnsServerScavenging { [CmdletBinding()] param($ScavengingState, $ScavengingInterval, $RefreshInterval, $NoRefreshInterval) $S.scavenging = $ScavengingState }
function Get-DnsServerRecursion { [pscustomobject]@{ Enable = $true } }
function Get-DnsServerStatistics { [pscustomobject]@{ TimeStatistics = [pscustomobject]@{ ServerStartTime = (Get-Date).AddHours(-5) }; Query2Statistics = [pscustomobject]@{ TotalQueries = [uint32]1234 } } }
function Get-DnsServerDiagnostics { [pscustomobject]@{ EnableLoggingToFile = $true; Queries = $false } }
function Get-DnsServerSetting { [pscustomobject]@{ ListeningIPAddress = @('192.0.2.10', 'fe80::1') } }
function Get-DnsServerForwarder { [pscustomobject]@{ UseRootHint = $true; IPAddress = $S.forwarders.ToArray() } }
function Add-DnsServerForwarder { [CmdletBinding()] param($IPAddress) [void]$S.forwarders.Add([Net.IPAddress]$IPAddress) }
function Remove-DnsServerForwarder { [CmdletBinding()] param($IPAddress, [switch]$Force) foreach ($x in @($S.forwarders | Where-Object { "$_" -eq "$IPAddress" })) { $S.forwarders.Remove($x) } }
function Show-DnsServerCache { [pscustomobject]@{ HostName = 'example.com.'; RecordType = 'A'; TimeToLive = [timespan]::FromMinutes(12); RecordData = [pscustomobject]@{ IPv4Address = [Net.IPAddress]'203.0.113.80' } } }
function Copy-Record($r) { [pscustomobject]@{ Zone = $r.Zone; HostName = $r.HostName; RecordType = $r.RecordType; TimeToLive = $r.TimeToLive; TimeStamp = $r.TimeStamp; RecordData = $r.RecordData.PSObject.Copy(); Real = $r } }
function Get-DnsServerResourceRecord { [CmdletBinding()] param($ZoneName, $Name, $RRType) @($S.records | Where-Object { $_.Zone -eq $ZoneName -and (-not $Name -or $_.HostName -eq $Name) -and (-not $RRType -or $_.RecordType -eq $RRType) } | ForEach-Object { Copy-Record $_ }) }
function Set-DnsServerResourceRecord { [CmdletBinding()] param($ZoneName, $OldInputObject, $NewInputObject) $OldInputObject.Real.RecordData = $NewInputObject.RecordData; $OldInputObject.Real.TimeToLive = $NewInputObject.TimeToLive }
function Remove-DnsServerResourceRecord { [CmdletBinding()] param($ZoneName, $InputObject, [switch]$Force) $S.records.Remove($InputObject.Real) }
function Add-DnsServerResourceRecord { [CmdletBinding()] param($ZoneName, $Name, $TimeToLive, [switch]$A, [switch]$AAAA, [switch]$CName, [switch]$MX, [switch]$Txt, [switch]$Srv, [switch]$Ptr, [switch]$NS, $IPv4Address, $IPv6Address, $HostNameAlias, $MailExchange, $Preference, $DescriptiveText, $DomainName, $Priority, $Weight, $Port, $PtrDomainName, $NameServer)
  $type = foreach ($t in 'A', 'AAAA', 'CName', 'MX', 'Txt', 'Srv', 'Ptr', 'NS') { if ($PSBoundParameters.ContainsKey($t)) { $t.ToUpperInvariant() } }
  $data = @{}; foreach ($k in 'IPv4Address', 'IPv6Address', 'HostNameAlias', 'MailExchange', 'Preference', 'DescriptiveText', 'DomainName', 'Priority', 'Weight', 'Port', 'PtrDomainName', 'NameServer') { if ($PSBoundParameters.ContainsKey($k)) { $data[$k] = $PSBoundParameters[$k] } }
  Record $ZoneName $Name $type $data $null }
function Add-DnsServerResourceRecordPtr { [CmdletBinding()] param($ZoneName, $Name, $PtrDomainName) Record $ZoneName $Name 'PTR' @{ PtrDomainName = $PtrDomainName } $null }
function Remove-DnsServerZone { [CmdletBinding()] param($Name, [switch]$Force) $S.zones.Remove((Get-DnsServerZone -Name $Name -ErrorAction Stop)) }
function Add-DnsServerPrimaryZone { [CmdletBinding()] param($Name, $ReplicationScope, $DynamicUpdate, $ZoneFile) Zone $Name 'Primary' ([bool]$ReplicationScope) $false $null }
# Gibt es sonst nur unter Windows.
function Get-CimInstance { [CmdletBinding()] param($ClassName) [pscustomobject]@{ DomainRole = 5; Domain = 'firma.example' } }
function Resolve-DnsName { [CmdletBinding()] param($Name, $Type, $Server, [switch]$DnsOnly, [switch]$QuickTimeout) if ("$Server" -eq '203.0.113.9') { throw 'Zeitüberschreitung' }; [pscustomobject]@{ Section = 'Answer'; Type = $Type; IPAddress = '192.0.2.80'; NameHost = 'a.root-servers.net' } }
Export-ModuleMember -Function *-Dns*, Get-CimInstance, Resolve-DnsName
