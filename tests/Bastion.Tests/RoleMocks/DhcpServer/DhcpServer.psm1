# Nachgebildete Befehle für die Tests: gleiche Namen und Felder wie im Modul DhcpServer von Windows Server, der Stand liegt nur im Speicher.
$ip = { param($x) [Net.IPAddress]$x }
$S = @{
  scopes = New-Object Collections.ArrayList; leases = New-Object Collections.ArrayList; reservations = New-Object Collections.ArrayList; options = New-Object Collections.ArrayList
  filters = New-Object Collections.ArrayList; exclusions = New-Object Collections.ArrayList; allow = $false; deny = $false; calls = New-Object Collections.ArrayList
}
function Add-Mock($list, $h) { [void]$S[$list].Add([pscustomobject]$h) }
Add-Mock scopes @{ ScopeId = (& $ip '192.0.2.0'); SubnetMask = (& $ip '255.255.255.0'); Name = 'Büro'; State = 'Active'; StartRange = (& $ip '192.0.2.50'); EndRange = (& $ip '192.0.2.200'); LeaseDuration = [timespan]::FromDays(8); Description = '' }
Add-Mock scopes @{ ScopeId = (& $ip '198.51.100.0'); SubnetMask = (& $ip '255.255.255.128'); Name = ''; State = 'Inactive'; StartRange = (& $ip '198.51.100.10'); EndRange = (& $ip '198.51.100.100'); LeaseDuration = [timespan]::MaxValue; Description = 'Gäste' }
Add-Mock exclusions @{ ScopeId = '192.0.2.0'; StartRange = (& $ip '192.0.2.60'); EndRange = (& $ip '192.0.2.70') }
$soon = (Get-Date).AddDays(3)
Add-Mock leases @{ IPAddress = (& $ip '192.0.2.51'); ScopeId = (& $ip '192.0.2.0'); ClientId = '02-00-5e-10-00-01'; HostName = 'pc-01.firma.example'; AddressState = 'Active'; LeaseExpiryTime = $soon; Description = $null }
Add-Mock leases @{ IPAddress = (& $ip '192.0.2.52'); ScopeId = (& $ip '192.0.2.0'); ClientId = '02-00-5e-10-00-02'; HostName = "drucker`0"; AddressState = 'ActiveReservation'; LeaseExpiryTime = $null; Description = 'Drucker im Flur' }
Add-Mock leases @{ IPAddress = (& $ip '192.0.2.53'); ScopeId = (& $ip '192.0.2.0'); ClientId = ''; HostName = 'BAD_ADDRESS'; AddressState = 'Declined'; LeaseExpiryTime = $soon; Description = $null }
Add-Mock leases @{ IPAddress = (& $ip '192.0.2.54'); ScopeId = (& $ip '192.0.2.0'); ClientId = '02-00-5e-10-00-04'; HostName = 'alt'; AddressState = 'Expired'; LeaseExpiryTime = $soon; Description = $null }
Add-Mock reservations @{ IPAddress = (& $ip '192.0.2.52'); ScopeId = (& $ip '192.0.2.0'); ClientId = '02-00-5e-10-00-02'; Name = 'drucker'; Description = 'Drucker im Flur'; Type = 'Both' }
Add-Mock options @{ Scope = ''; OptionId = 6; Name = 'DNS-Server'; Value = @('192.0.2.10', '192.0.2.11'); VendorClass = ''; UserClass = ''; PolicyName = '' }
Add-Mock options @{ Scope = '192.0.2.0'; OptionId = 3; Name = 'Router'; Value = @('192.0.2.1'); VendorClass = ''; UserClass = ''; PolicyName = '' }
Add-Mock filters @{ MacAddress = '02-00-5e-10-00-09'; List = 'Deny'; Description = 'verloren' }

function Get-DhcpServerSetting { [pscustomobject]@{ IsAuthorized = $true; IsDomainJoined = $true; ConflictDetectionAttempts = 0 } }
function Get-DhcpServerv4Binding { [pscustomobject]@{ InterfaceAlias = 'Ethernet'; IPAddress = (& $ip '192.0.2.10'); BindingState = $true } }
function Get-DhcpServerv4Statistics { [pscustomobject]@{ ServerStartTime = (Get-Date).AddDays(-2); Requests = 41; Acks = 40; Naks = 1; Declines = 0; Discovers = 9; Offers = 9; TotalAddresses = 200; AddressesInUse = 3; AddressesAvailable = 197; PercentageInUse = 1.5 } }
function Get-DhcpServerv4DnsSetting { [pscustomobject]@{ DynamicUpdates = 'OnClientRequest'; NameProtection = $false } }
function Get-DhcpServerDatabase { [pscustomobject]@{ BackupPath = [IO.Path]::GetTempPath() + 'gibt-es-nicht'; BackupInterval = 60; LoggingEnabled = $true } }
function Get-DhcpServerAuditLog { throw 'Zugriff verweigert' }
function Get-DhcpServerv4FilterList { [pscustomobject]@{ Allow = $S.allow; Deny = $S.deny } }
function Set-DhcpServerv4FilterList($Allow, $Deny) { if ($null -ne $Allow) { $S.allow = $Allow }; if ($null -ne $Deny) { $S.deny = $Deny } }
function Get-DhcpServerv4Scope { [CmdletBinding()] param($ScopeId) $r = @($S.scopes | Where-Object { -not $ScopeId -or "$($_.ScopeId)" -eq "$ScopeId" }); if ($ScopeId -and -not $r.Count) { Write-Error "Bereich $ScopeId fehlt" } else { $r } }
function Get-DhcpServerv4ScopeStatistics { [pscustomobject]@{ ScopeId = (& $ip '192.0.2.0'); PercentageInUse = 92.05; AddressesFree = 11; AddressesInUse = 129 } }
function Get-DhcpServerv4Failover { [CmdletBinding()] param($ScopeId) [pscustomobject]@{ Name = 'srv1-srv2'; PartnerServer = 'srv2.firma.example'; Mode = 'LoadBalance'; LoadBalancePercent = 50; State = 'CommunicationInterrupted'; ScopeId = @((& $ip '192.0.2.0')) } | Where-Object { -not $ScopeId -or "$ScopeId" -eq '192.0.2.0' } }
function Get-DhcpServerv4OptionValue { [CmdletBinding()] param($ScopeId, $OptionId) $r = @($S.options | Where-Object { $_.Scope -eq "$ScopeId" -and (-not $OptionId -or $_.OptionId -eq $OptionId) }); if ($OptionId -and -not $r.Count) { Write-Error 'Option fehlt' } else { $r } }
function Get-DhcpServerv4OptionDefinition { [CmdletBinding()] param($OptionId) if ($OptionId -in 3, 6, 15, 42, 66) { [pscustomobject]@{ OptionId = $OptionId } } else { Write-Error 'unbekannt' } }
function Set-DhcpServerv4OptionValue { [CmdletBinding()] param($ScopeId, $OptionId, $Value, [switch]$Force, $VendorClass, $UserClass, $PolicyName) Remove-DhcpServerv4OptionValue -ScopeId $ScopeId -OptionId $OptionId; Add-Mock options @{ Scope = "$ScopeId"; OptionId = $OptionId; Name = "Option $OptionId"; Value = @($Value); VendorClass = "$VendorClass"; UserClass = "$UserClass"; PolicyName = "$PolicyName" } }
function Remove-DhcpServerv4OptionValue { [CmdletBinding()] param($ScopeId, $OptionId, $VendorClass, $UserClass, $PolicyName) foreach ($o in @($S.options | Where-Object { $_.Scope -eq "$ScopeId" -and $_.OptionId -eq $OptionId })) { $S.options.Remove($o) } }
function Get-DhcpServerv4ExclusionRange { [CmdletBinding()] param($ScopeId) @($S.exclusions | Where-Object { $_.ScopeId -eq "$ScopeId" }) }
function Add-DhcpServerv4ExclusionRange { [CmdletBinding()] param($ScopeId, $StartRange, $EndRange) Add-Mock exclusions @{ ScopeId = "$ScopeId"; StartRange = $StartRange; EndRange = $EndRange } }
function Remove-DhcpServerv4ExclusionRange { [CmdletBinding()] param($ScopeId, $StartRange, $EndRange) foreach ($o in @($S.exclusions | Where-Object { $_.ScopeId -eq "$ScopeId" -and "$($_.StartRange)" -eq $StartRange })) { $S.exclusions.Remove($o) } }
function Get-DhcpServerv4Lease { [CmdletBinding()] param($ScopeId, $IPAddress, [switch]$AllLeases) @($S.leases | Where-Object { (-not $ScopeId -or "$($_.ScopeId)" -eq "$ScopeId") -and (-not $IPAddress -or "$($_.IPAddress)" -eq "$IPAddress") }) }
function Remove-DhcpServerv4Lease { [CmdletBinding()] param($IPAddress) foreach ($o in @($S.leases | Where-Object { "$($_.IPAddress)" -eq "$IPAddress" })) { $S.leases.Remove($o) } }
function Get-DhcpServerv4Reservation { [CmdletBinding()] param($ScopeId) @($S.reservations | Where-Object { "$($_.ScopeId)" -eq "$ScopeId" }) }
function Get-DhcpServerv4FreeIPAddress { [CmdletBinding()] param($ScopeId) '192.0.2.77' }
function Add-DhcpServerv4Reservation { [CmdletBinding()] param($ScopeId, $IPAddress, $ClientId, $Name, $Description) if (@($S.reservations | Where-Object { "$($_.IPAddress)" -eq "$IPAddress" }).Count) { throw "$IPAddress ist schon reserviert." }; Add-Mock reservations @{ IPAddress = $IPAddress; ScopeId = "$ScopeId"; ClientId = $ClientId; Name = $Name; Description = $Description } }
function Remove-DhcpServerv4Reservation { [CmdletBinding()] param($IPAddress) foreach ($o in @($S.reservations | Where-Object { "$($_.IPAddress)" -eq "$IPAddress" })) { $S.reservations.Remove($o) } }
function Get-DhcpServerv4Filter { $S.filters.ToArray() }
function Add-DhcpServerv4Filter { [CmdletBinding()] param($MacAddress, $List, $Description, [switch]$Force) Add-Mock filters @{ MacAddress = $MacAddress; List = $List; Description = $Description } }
function Add-DhcpServerv4Scope { [CmdletBinding()] param($Name, $StartRange, $EndRange, $SubnetMask, $LeaseDuration, $Description, $State) $n = ([Net.IPAddress]$StartRange).GetAddressBytes(); $m = ([Net.IPAddress]$SubnetMask).GetAddressBytes(); $id = (0..3 | ForEach-Object { $n[$_] -band $m[$_] }) -join '.'; Add-Mock scopes @{ ScopeId = (& $ip $id); SubnetMask = (& $ip $SubnetMask); Name = $Name; State = $State; StartRange = $StartRange; EndRange = $EndRange; LeaseDuration = $LeaseDuration; Description = $Description } }
function Set-DhcpServerv4Scope { [CmdletBinding()] param($ScopeId, $Name, $Description, $LeaseDuration, $StartRange, $EndRange, $State) $x = Get-DhcpServerv4Scope -ScopeId $ScopeId -ErrorAction Stop; foreach ($k in 'Name', 'Description', 'LeaseDuration', 'StartRange', 'EndRange', 'State') { if ($PSBoundParameters.ContainsKey($k)) { $x.$k = $PSBoundParameters[$k] } } }
function Remove-DhcpServerv4Scope { [CmdletBinding()] param($ScopeId, [switch]$Force) $x = Get-DhcpServerv4Scope -ScopeId $ScopeId -ErrorAction Stop; $S.scopes.Remove($x) }
Export-ModuleMember -Function *-Dhcp*
