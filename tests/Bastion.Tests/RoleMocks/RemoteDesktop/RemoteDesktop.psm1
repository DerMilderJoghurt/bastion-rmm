$A = New-Object Collections.ArrayList
[void]$A.Add([pscustomobject]@{ CollectionName = 'Büro'; Alias = 'wawi'; DisplayName = 'Warenwirtschaft'; FilePath = 'C:\WaWi\wawi.exe'; ShowInWebAccess = $true; UserGroups = @('FIRMA\G_Lager') })
function Get-RDSessionCollection { [CmdletBinding()] param($ConnectionBroker) [pscustomobject]@{ CollectionName = 'Büro'; CollectionAlias = 'Buero'; CollectionDescription = 'Alle'; ResourceType = 'RemoteApp programs' } }
function Get-RDSessionHost { [CmdletBinding()] param($CollectionName, $ConnectionBroker) [pscustomobject]@{ SessionHost = [Net.Dns]::GetHostName(); NewConnectionAllowed = 'Yes' }; [pscustomobject]@{ SessionHost = 'ts2.firma.example'; NewConnectionAllowed = 'NotUntilReboot' } }
function Get-RDSessionCollectionConfiguration { [CmdletBinding()] param($CollectionName, [switch]$UserGroup, $ConnectionBroker) [pscustomobject]@{ UserGroup = @('FIRMA\G_Mitarbeiter') } }
function Set-RDSessionCollectionConfiguration { [CmdletBinding()] param($CollectionName, $DisconnectedSessionLimitMin, $IdleSessionLimitMin, $ActiveSessionLimitMin, $ConnectionBroker) }
function Get-RDRemoteApp { [CmdletBinding()] param($CollectionName, $ConnectionBroker) $A.ToArray() }
function New-RDRemoteApp { [CmdletBinding()] param($CollectionName, $DisplayName, $FilePath, $ShowInWebAccess, $ConnectionBroker) [void]$A.Add([pscustomobject]@{ CollectionName = $CollectionName; Alias = $DisplayName; DisplayName = $DisplayName; FilePath = $FilePath; ShowInWebAccess = $ShowInWebAccess; UserGroups = @() }) }
function Set-RDRemoteApp { [CmdletBinding()] param($CollectionName, $Alias, $DisplayName, $ShowInWebAccess, $ConnectionBroker) $x = $A | Where-Object { $_.Alias -eq $Alias }; $x.DisplayName = $DisplayName; $x.ShowInWebAccess = $ShowInWebAccess }
function Remove-RDRemoteApp { [CmdletBinding()] param($CollectionName, $Alias, $ConnectionBroker, [switch]$Force) $A.Remove(($A | Where-Object { $_.Alias -eq $Alias })) }
Export-ModuleMember -Function *-RD*
