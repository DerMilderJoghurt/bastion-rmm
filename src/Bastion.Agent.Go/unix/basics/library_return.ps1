$bastionR=ConvertFrom-Json $env:BASTION_RETURN; Remove-Item env:BASTION_RETURN
$bastionR=@{ mark=$bastionR.mark; all=$bastionR.all; names=@($bastionR.names); done=$false; run={
  param($r)
  if ($r.done) { return }; $r.done=$true; $ErrorActionPreference='SilentlyContinue'; Set-StrictMode -Off
  $inv=[Globalization.CultureInfo]::InvariantCulture
  $flat={ param($x)
    if ($null -eq $x) { 'null','' }
    elseif ($x -is [Security.SecureString] -or $x -is [Management.Automation.PSCredential]) { 'secret','' }
    elseif ($x -is [bool] -or $x -is [switch]) { 'bool',"$x".ToLowerInvariant() }
    elseif ($x -is [datetime]) { 'date',$x.ToString('yyyy-MM-ddTHH:mm:ss',$inv) }
    elseif ($x -is [ValueType] -and $x -isnot [enum] -and 'SByte','Byte','Int16','UInt16','Int32','UInt32','Int64','UInt64','Single','Double','Decimal','BigInteger' -contains $x.GetType().Name) { 'number',([IFormattable]$x).ToString($null,$inv) }
    elseif ($x -is [string] -or $x -is [ValueType] -or $x -is [uri] -or $x -is [version] -or $x -is [Net.IPAddress]) { 'text',"$x" }
    else { 'object',$x.GetType().Name }
  }
  $code={ param($x) $x=[string]$x; if ($x.Length -gt $most) { $x=$x.Substring(0,$most) }; [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($x.Replace([string][char]0,''))) }
  $lines=@(foreach ($v in @(Get-Variable -Scope Global)) {
    $most=16000; if ($r.names -notcontains $v.Name) { $most=2000 }
    if ($most -eq 2000 -and (-not $r.all -or $r.old -contains $v.Name -or $v.Name -like 'bastion*' -or 'args','error','foreach','input','LASTEXITCODE','Matches','MyInvocation','PSBoundParameters','PSCmdlet','PSItem','StackTrace','switch','this','_','$','?','^' -contains $v.Name)) { continue }
    $x=$v.Value; $f=@(& $flat $x)
    if ($f[0] -ne 'object') { $f[0],(& $code $v.Name),(& $code $f[1]) -join ' ' }
    elseif ($x -is [Collections.IList]) {
      $n=0; $parts=@(foreach ($e in $x) { if ($n++ -ge 200) { break }; $g=@(& $flat $e); if ($g[0] -eq 'object') { $parts=$null; break }; & $code $(if ($g[0] -eq 'secret') { '***' } else { $g[1] }) })
      if (@($x).Count -gt 0 -and $parts.Count -eq 0) { 'object',(& $code $v.Name),(& $code $f[1]) -join ' ' } else { (@('list',(& $code $v.Name))+$parts) -join ' ' }
    }
    else {
      $n=0; $pairs=if ($x -is [Collections.IDictionary]) { $x.GetEnumerator() } elseif ($x -is [Management.Automation.PSCustomObject]) { $x.PSObject.Properties | Where-Object { $_.MemberType -eq 'NoteProperty' } } else { @() }
      $text=@(foreach ($e in $pairs) { if ($n++ -ge 20) { break }; $g=@(& $flat $e.Value); [string]$(if ($e -is [Collections.DictionaryEntry]) { $e.Key } else { $e.Name })+'='+$(if ($g[0] -eq 'secret') { '***' } else { $g[1] }) }) -join '; '
      'object',(& $code $v.Name),(& $code $(if ($text) { $text } else { $f[1] })) -join ' '
    }
  } )
  if ($lines.Count -gt 300) { $lines=$lines[0..299] }
  [Console]::Out.Write("`n"+$r.mark+"`n"+($lines -join "`n")+"`n"+$r.mark+"`n"); [Console]::Out.Flush()
} }
$bastionR.old=@(Get-Variable -Scope Global | ForEach-Object { $_.Name })
$null=Register-EngineEvent -SourceIdentifier PowerShell.Exiting -SupportEvent -Action { & $global:bastionR.run $global:bastionR }
