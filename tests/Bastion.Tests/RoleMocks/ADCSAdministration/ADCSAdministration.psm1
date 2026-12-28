$T = New-Object Collections.ArrayList; [void]$T.Add('WebserverAlt'); [void]$T.Add('Machine')
function Get-CATemplate { foreach ($n in $T.ToArray()) { [pscustomobject]@{ Name = $n } } }
function Add-CATemplate { [CmdletBinding()] param($Name, [switch]$Force) [void]$T.Add($Name) }
function Remove-CATemplate { [CmdletBinding()] param($Name, [switch]$Force) $T.Remove($Name) }
Export-ModuleMember -Function *-CATemplate
