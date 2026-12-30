using System.Text;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Variablen eines Skripts (ab 0.108.0): Nach dem Lauf stehen sie zwischen zwei Marken in der Ausgabe, eine je Zeile: Art, Name und Wert, die letzten beiden als Base64.
/// Die Eingabeaufforderung meldet stattdessen alle ihre Umgebungsvariablen als Name=Wert.
/// </summary>
internal static partial class ScriptVariables
{
    public const string Variable = "BASTION_RETURN";
    private const int MostWanted = 16_000, MostSeen = 500, MostItems = 200, MostVariables = 300;

    /// <summary>Der Name verrät, dass hier vermutlich ein Geheimnis steht. Das zeigt auch der Test nicht.</summary>
    [GeneratedRegex("pass(w|$|_)|pwd|kennw|secret|geheim|token|api_?key|credential|private_?key", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SecretName();

    /// <summary>Steht genauso in library_return.ps1 des Go-Agents. „exit“ und ein Abbruch durch einen Fehler enden erst nach PowerShell.Exiting.</summary>
    internal const string PowerShell = """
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
        """;

    public static string Start(string start) => start.Replace(". $bastionS @bastionP", PowerShell.ReplaceLineEndings("\n") + "\n. $bastionS @bastionP\n& $bastionR.run $bastionR", StringComparison.Ordinal);

    /// <summary>
    /// Die Datei ruft sich selbst auf, damit „exit /b“ und „goto :eof“ im Skript hierher zurückkommen. Ein „exit“ ohne /b beendet alles, dann gibt es keine Variablen.
    /// </summary>
    public static string Batch(string script, string mark) => $"""
        @echo off
        @chcp 65001>nul
        @if defined BASTION_INNER goto bastion_script
        @echo {Before(mark)}
        @set
        @echo {Before(mark)}
        @set "BASTION_INNER=1"
        @call "%~f0"
        @set "BASTION_CODE=%errorlevel%"
        @echo off
        @echo(
        @echo {mark}
        @set
        @echo {mark}
        @exit /b %BASTION_CODE%
        :bastion_script
        @set "BASTION_INNER="

        """.ReplaceLineEndings("\r\n") + script.ReplaceLineEndings("\r\n") + "\r\n";

    public static string Before(string mark) => mark.Replace("bastion", "vorher", StringComparison.Ordinal);

    /// <summary>Ausgabe von „set“ zum Vergleichen. Vor dem Start als Benutzer ist seine Umgebung hier nicht bekannt.</summary>
    public static Dictionary<string, string> Environment(string? text) => (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.IndexOf('=', StringComparison.Ordinal) > 0)
        .GroupBy(l => l[..l.IndexOf('=', StringComparison.Ordinal)], l => l[(l.IndexOf('=', StringComparison.Ordinal) + 1)..], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    /// <param name="before">Bei der Eingabeaufforderung: Umgebung vor dem Start. Nur was neu oder anders ist, kommt vom Skript.</param>
    public static List<ScriptVariableDto> Read(string text, ScriptSetupDto setup, Dictionary<string, string>? before)
    {
        List<ScriptVariableDto> list = [];
        var secrets = ScriptMask.Secrets(setup);
        foreach (var line in text.Split('\n'))
        {
            string name, type;
            List<string> values;
            if (before is not null)
            {
                var row = line.TrimEnd('\r');
                if (row.IndexOf('=', StringComparison.Ordinal) is var at && at < 1) continue;
                (name, type, values) = (row[..at], "text", [row[(at + 1)..]]);
                if (name.StartsWith("BASTION_", StringComparison.OrdinalIgnoreCase) || name.Equals("PROMPT", StringComparison.OrdinalIgnoreCase) || before.TryGetValue(name, out var old) && old == values[0]) continue;
            }
            else
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length < 2) continue;
                try { values = [.. parts.Skip(1).Select(p => Encoding.UTF8.GetString(Convert.FromBase64String(p)).Replace("\0", ""))]; }
                catch (FormatException) { continue; }
                (name, type) = (values[0], parts[0]);
                values.RemoveAt(0);
            }
            var input = setup.Values?.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var wanted = setup.Return?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
            if (!wanted && (!setup.All || input is not null)) continue;
            string Fit(string value) => ScriptMask.Apply(value, secrets) is var v && v.Length > (wanted ? MostWanted : MostSeen) ? v[..(wanted ? MostWanted : MostSeen)] : v;
            list.Add(type == ScriptVariableDto.Secret || !wanted && SecretName().IsMatch(name) || input?.Type == "password" ? new(name, ScriptVariableDto.Secret, "")
                : type == ScriptVariableDto.List ? new(name, type, "", [.. values.Take(MostItems).Select(Fit)]) : new(name, type, values.Count > 0 ? Fit(values[0]) : ""));
            if (list.Count >= MostVariables) break;
        }
        return list;
    }
}
