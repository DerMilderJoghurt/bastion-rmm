# Nachgebildete Befehle für die Tests, siehe DhcpServer.
$F = New-Object Collections.ArrayList
$here = [IO.Path]::GetTempPath()
[void]$F.Add(@{ Path = '\\firma.example\Dateien\Daten'; State = 'Online'; Description = ''; Targets = (New-Object Collections.ArrayList) })
[void]$F[0].Targets.Add([pscustomobject]@{ TargetPath = $here; State = 'Online'; ReferralPriorityClass = 'SiteCostNormal' })
[void]$F[0].Targets.Add([pscustomobject]@{ TargetPath = '\\alt\weg'; State = 'Online'; ReferralPriorityClass = 'GlobalLow' })
function Get-DfsnRoot { [CmdletBinding()] param($ComputerName) [pscustomobject]@{ Path = '\\firma.example\Dateien'; State = 'Online'; Description = 'Hauptpfad' } }
function Get-DfsnRootTarget { [CmdletBinding()] param($Path) [pscustomobject]@{ TargetPath = $here; State = 'Online'; ReferralPriorityClass = 'SiteCostNormal' } }
function Get-DfsnFolder { [CmdletBinding()] param($Path) $r = @($F | Where-Object { $_.Path -like $Path } | ForEach-Object { [pscustomobject]@{ Path = $_.Path; State = $_.State; Description = $_.Description } }); if (-not $r.Count) { Write-Error 'fehlt' } else { $r } }
function Get-DfsnFolderTarget { [CmdletBinding()] param($Path) ($F | Where-Object { $_.Path -eq $Path }).Targets.ToArray() }
function New-DfsnFolder { [CmdletBinding()] param($Path, $TargetPath, $Description) $n = @{ Path = $Path; State = 'Online'; Description = $Description; Targets = (New-Object Collections.ArrayList) }; [void]$n.Targets.Add([pscustomobject]@{ TargetPath = $TargetPath; State = 'Online'; ReferralPriorityClass = 'SiteCostNormal' }); [void]$F.Add($n) }
function New-DfsnFolderTarget { [CmdletBinding()] param($Path, $TargetPath) [void]($F | Where-Object { $_.Path -eq $Path }).Targets.Add([pscustomobject]@{ TargetPath = $TargetPath; State = 'Online'; ReferralPriorityClass = 'SiteCostNormal' }) }
function Set-DfsnFolderTarget { [CmdletBinding()] param($Path, $TargetPath, $State) (Get-DfsnFolderTarget $Path | Where-Object { $_.TargetPath -eq $TargetPath }).State = $State }
function Remove-DfsnFolderTarget { [CmdletBinding()] param($Path, $TargetPath, [switch]$Force) $t = ($F | Where-Object { $_.Path -eq $Path }).Targets; $t.Remove(($t | Where-Object { $_.TargetPath -eq $TargetPath })) }
function Remove-DfsnFolder { [CmdletBinding()] param($Path, [switch]$Force) $F.Remove(($F | Where-Object { $_.Path -eq $Path })) }
Export-ModuleMember -Function *-Dfsn*
