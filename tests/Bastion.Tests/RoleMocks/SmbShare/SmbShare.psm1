# Nachgebildete Befehle für die Tests, siehe DhcpServer.
$S = @{ files = New-Object Collections.ArrayList; sessions = New-Object Collections.ArrayList }
$here = [IO.Path]::GetTempPath().TrimEnd('/', '\')
[void]$S.sessions.Add([pscustomobject]@{ SessionId = [uint64]71; ClientUserName = 'FIRMA\anna.muster'; ClientComputerName = '192.0.2.41'; NumOpens = 3; SecondsExists = 7200; SecondsIdle = 65; Dialect = '3.1.1' })
[void]$S.sessions.Add([pscustomobject]@{ SessionId = [uint64]72; ClientUserName = ''; ClientComputerName = '[2001:db8::7]'; NumOpens = 0; SecondsExists = 60; SecondsIdle = 0; Dialect = '1.5' })
[void]$S.files.Add([pscustomobject]@{ FileId = [uint64]901; SessionId = [uint64]71; Path = 'D:\Daten\Vertrieb\Kalkulation.xlsx'; ClientUserName = 'FIRMA\anna.muster'; ClientComputerName = '192.0.2.41'; Permissions = 0x12019F })
[void]$S.files.Add([pscustomobject]@{ FileId = [uint64]902; SessionId = [uint64]71; Path = 'D:\Daten\Liste.pdf'; ClientUserName = 'FIRMA\anna.muster'; ClientComputerName = '192.0.2.41'; Permissions = 0x120089 })
[void]$S.files.Add([pscustomobject]@{ FileId = [uint64]903; SessionId = [uint64]71; Path = 'D:\Daten\'; ClientUserName = 'FIRMA\anna.muster'; ClientComputerName = '192.0.2.41'; Permissions = 0x100081 })
function Get-SmbServerConfiguration { [pscustomobject]@{ EnableSMB1Protocol = $false; EncryptData = $false; RequireSecuritySignature = $true } }
function Get-SmbShare {
  [pscustomobject]@{ Name = 'Daten'; Path = $here; Description = 'Gemeinsame Ablage'; CurrentUsers = 2; Special = $false; ShareType = 'FileSystemDirectory'; CachingMode = 'Manual'; EncryptData = $false; FolderEnumerationMode = 'AccessBased' }
  [pscustomobject]@{ Name = 'Scans'; Path = "$here/gibt-es-nicht"; Description = ''; CurrentUsers = 0; Special = $false; ShareType = 'FileSystemDirectory'; CachingMode = 'None'; EncryptData = $true; FolderEnumerationMode = 'Unrestricted' }
  [pscustomobject]@{ Name = 'C$'; Path = 'C:\'; Description = ''; CurrentUsers = 0; Special = $true; ShareType = 'FileSystemDirectory'; CachingMode = 'Manual' }
  [pscustomobject]@{ Name = 'SYSVOL'; Path = $here; Description = 'Anmeldeserver'; CurrentUsers = 1; Special = $false; ShareType = 'FileSystemDirectory'; CachingMode = 'Manual' }
}
function Get-SmbShareAccess($Name) { [pscustomobject]@{ AccountName = 'FIRMA\G_Mitarbeiter'; AccessControlType = 'Allow'; AccessRight = 'Change' }; [pscustomobject]@{ AccountName = 'FIRMA\Gast'; AccessControlType = 'Deny'; AccessRight = 'Full' } }
function Get-SmbSession { $S.sessions.ToArray() }
function Get-SmbOpenFile { $S.files.ToArray() }
function Close-SmbOpenFile { [CmdletBinding()] param($FileId, [switch]$Force) $f = $S.files | Where-Object { $_.FileId -eq $FileId }; if (-not $f) { throw 'Die Datei ist nicht mehr offen.' }; $S.files.Remove($f) }
function Close-SmbSession { [CmdletBinding()] param($SessionId, [switch]$Force) $f = $S.sessions | Where-Object { $_.SessionId -eq $SessionId }; if (-not $f) { throw 'Die Sitzung gibt es nicht mehr.' }; $S.sessions.Remove($f) }
Export-ModuleMember -Function *-Smb*
