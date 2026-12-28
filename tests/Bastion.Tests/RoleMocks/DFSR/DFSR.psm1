function Set-DfsrMembership { [CmdletBinding(SupportsShouldProcess)] param($GroupName, $FolderName, $ComputerName, $StagingPathQuotaInMB, [switch]$Force) $global:BastionStaging = $StagingPathQuotaInMB }
Export-ModuleMember -Function *-Dfsr*
