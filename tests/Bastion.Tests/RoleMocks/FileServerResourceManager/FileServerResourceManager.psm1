# Nachgebildete Befehle für die Tests, siehe DhcpServer.
$Q = New-Object Collections.ArrayList
[void]$Q.Add([pscustomobject]@{ Path = 'D:\Profile\anna'; Size = [uint64]10GB; Usage = [uint64]9.6GB; SoftLimit = $false; Disabled = $false; Threshold = @([pscustomobject]@{ Percentage = 95 }, [pscustomobject]@{ Percentage = 85 }) })
function Get-FsrmQuota { $Q.ToArray() }
function New-FsrmAction { [CmdletBinding()] param($Type, $EventType, $Body, $RunLimitInterval) [pscustomobject]$PSBoundParameters }
function New-FsrmQuotaThreshold { [CmdletBinding()] param($Percentage, $Action) [pscustomobject]@{ Percentage = $Percentage; Action = $Action } }
function New-FsrmQuota { [CmdletBinding()] param($Path, $Size, $Threshold, [switch]$SoftLimit) [void]$Q.Add([pscustomobject]@{ Path = $Path; Size = $Size; Usage = [uint64]0; SoftLimit = [bool]$SoftLimit; Disabled = $false; Threshold = @($Threshold) }) }
function Set-FsrmQuota { [CmdletBinding()] param($Path, $Size, $Threshold, [switch]$SoftLimit) $x = $Q | Where-Object { $_.Path -eq $Path }; $x.Size = $Size; $x.SoftLimit = [bool]$SoftLimit; $x.Threshold = @($Threshold) }
function Remove-FsrmQuota { [CmdletBinding(SupportsShouldProcess)] param($Path) $x = $Q | Where-Object { $_.Path -eq $Path }; if (-not $x) { throw 'Das Kontingent fehlt.' }; $Q.Remove($x) }
Export-ModuleMember -Function *-Fsrm*
