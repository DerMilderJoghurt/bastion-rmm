# Nachgebildete Befehle für die Tests, siehe DhcpServer. Drucker und Aufträge kommen aus Windows.psm1.
Import-Module Windows
$P = New-Object Collections.ArrayList
[void]$P.Add([pscustomobject]@{ Name = 'IP_192.0.2.20'; PrinterHostAddress = '192.0.2.20' }); [void]$P.Add([pscustomobject]@{ Name = 'IP_192.0.2.29'; PrinterHostAddress = '192.0.2.29' }); [void]$P.Add([pscustomobject]@{ Name = 'LPT1:'; PrinterHostAddress = $null })
$D = New-Object Collections.ArrayList
[void]$D.Add([pscustomobject]@{ Name = 'Universal PCL6'; Manufacturer = 'Beispiel'; MajorVersion = 3; DriverVersion = [uint64]0x0007000200010005; PrinterEnvironment = 'Windows x64' }); [void]$D.Add([pscustomobject]@{ Name = 'Tintendrucker 2014'; Manufacturer = 'Beispiel'; MajorVersion = 3; DriverVersion = [uint64]0; PrinterEnvironment = 'Windows x64' })
function Get-PrinterPort { $P.ToArray() }
function Add-PrinterPort { [CmdletBinding()] param($Name, $PrinterHostAddress) [void]$P.Add([pscustomobject]@{ Name = $Name; PrinterHostAddress = $PrinterHostAddress }) }
function Remove-PrinterPort { [CmdletBinding()] param($Name) $P.Remove(($P | Where-Object { $_.Name -eq $Name })) }
function Get-PrinterDriver { $D.ToArray() }
function Remove-PrinterDriver { [CmdletBinding()] param($Name, $PrinterEnvironment, [switch]$RemoveFromDriverStore) if ($RemoveFromDriverStore) { throw 'Das Paket wird noch benutzt.' }; $D.Remove(($D | Where-Object { $_.Name -eq $Name })) }
function Add-Printer { [CmdletBinding()] param($Name, $DriverName, $PortName, [switch]$Shared, $ShareName, $Location, $Comment) $global:BastionPrinters += [pscustomobject]@{ Name = $Name; DriverName = $DriverName; PortName = $PortName; Shared = [bool]$Shared; ShareName = $ShareName; Location = $Location; Comment = $Comment; PrinterState = 0; PrinterStatus = 3; DetectedErrorState = 0; WorkOffline = $false } }
function Remove-Printer { [CmdletBinding()] param($Name) $global:BastionPrinters = @($global:BastionPrinters | Where-Object { $_.Name -ne $Name }) }
function Restart-PrintJob { [CmdletBinding()] param($PrinterName, $ID) }
function Remove-PrintJob { [CmdletBinding()] param($PrinterName, $ID) $global:BastionJobs = @($global:BastionJobs | Where-Object { $_.JobId -ne $ID }) }
Export-ModuleMember -Function *-Print*
