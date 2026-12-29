$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8
try { $bastionB=$Host.UI.RawUI.BufferSize; $bastionB.Width=240; $Host.UI.RawUI.BufferSize=$bastionB } catch { }
$global:LASTEXITCODE=0
$bastionS=$env:BASTION_SCRIPT; Remove-Item env:BASTION_SCRIPT
for ($bastionN=1; $true; $bastionN++) { $bastionE='BASTION_SCRIPT_'+$bastionN; $bastionT=[Environment]::GetEnvironmentVariable($bastionE); if ($null -eq $bastionT) { break }; $bastionS+=$bastionT; [Environment]::SetEnvironmentVariable($bastionE,$null) }
$bastionV=ConvertFrom-Json $env:BASTION_VALUES; Remove-Item env:BASTION_VALUES
$bastionS=[scriptblock]::Create($bastionS); $bastionP=@{}; $bastionK=@{}
if ($bastionS.Ast.ParamBlock) { foreach ($bastionE in $bastionS.Ast.ParamBlock.Parameters) { $bastionK[$bastionE.Name.VariablePath.UserPath]=$bastionE.StaticType } }
foreach ($bastionE in $bastionV) {
  $bastionT=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($bastionE.v))
  if ($bastionE.t -eq 'number') { $bastionT=[double]::Parse($bastionT,[Globalization.CultureInfo]::InvariantCulture); if ([Math]::Abs($bastionT) -lt 1e15 -and $bastionT -eq [Math]::Floor($bastionT)) { $bastionT=[long]$bastionT } }
  elseif ($bastionE.t -eq 'bool') { $bastionT=$bastionT -eq 'true' }
  elseif ($bastionE.t -eq 'date') { $bastionT=[datetime]::Parse($bastionT,[Globalization.CultureInfo]::InvariantCulture) }
  elseif ($bastionE.t -eq 'password' -and $bastionK[$bastionE.n] -eq [Security.SecureString]) { $bastionB=New-Object Security.SecureString; foreach ($bastionC in $bastionT.ToCharArray()) { $bastionB.AppendChar($bastionC) }; $bastionT=$bastionB }
  if ($bastionK.ContainsKey($bastionE.n)) { $bastionP[$bastionE.n]=$bastionT } else { Set-Variable -Name $bastionE.n -Value $bastionT }
}
Remove-Variable bastionB,bastionC,bastionE,bastionK,bastionN,bastionT,bastionV -ErrorAction SilentlyContinue
. $bastionS @bastionP
exit $LASTEXITCODE
