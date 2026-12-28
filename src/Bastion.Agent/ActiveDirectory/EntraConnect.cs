using System.Globalization;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>
/// Microsoft Entra Connect auf dem Server, auf dem es läuft (ab 0.103.0): Zustand, Läufe, Fehler und der Anstoß von Hand. Benutzt die Befehle, die Microsoft mit
/// installiert (Modul ADSync). Die Löschbremse und die Anmeldung bei Entra fasst Bastion nie an.
/// </summary>
internal static partial class EntraConnect
{
    private const string Sync = "ADSync", CloudAgent = "AADConnectProvisioningAgent";

    /// <summary>Jeder Teil steht für sich: Ältere Versionen kennen nicht alle Befehle.</summary>
    internal const string State = """
        $o = [ordered]@{ version = $null; cloudVersion = $null; service = 'missing'; cloudService = 'missing'; since = $null; cloudSince = $null; schedule = $null; tenant = $null; domains = @(); app = $null; passwords = $null; passwordUtc = $null
          database = $null; databaseMb = $null; objects = $null; stopUtc = $null; stopText = $null; runs = @(); errors = @(); problem = $null }
        function iso($d) { if ($d -and $d.Year -gt 1980) { if ("$($d.Kind)" -eq 'Unspecified') { $d = [DateTime]::SpecifyKind($d, 'Utc') }; $d.ToUniversalTime().ToString('o') } else { $null } }
        function service($n) {
          $s = Get-CimInstance Win32_Service -Filter "Name='$n'"
          if (-not $s) { return @('missing', $null) }
          $t = $null; if ($s.ProcessId) { try { $t = iso ((Get-Process -Id $s.ProcessId).StartTime.ToUniversalTime()) } catch { } }
          @($(if ($s.State -eq 'Running') { 'running' } else { 'stopped' }), $t)
        }
        $x = service 'ADSync'; $o.service = $x[0]; $o.since = $x[1]
        $x = service 'AADConnectProvisioningAgent'; $o.cloudService = $x[0]; $o.cloudSince = $x[1]
        $apps = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName }
        $o.version = "$(($apps | Where-Object { $_.DisplayName -match '^Microsoft (Azure AD|Entra) Connect( Sync)?$' } | Select-Object -First 1).DisplayVersion)"
        $o.cloudVersion = "$(($apps | Where-Object { $_.DisplayName -match 'Provisioning Agent' -and $_.DisplayName -match 'Azure|Entra' } | Select-Object -First 1).DisplayVersion)"
        if ($o.service -eq 'running') {
          try {
            Import-Module ADSync -Verbose:$false
            $s = Get-ADSyncScheduler
            $every = if ($s.CurrentlyEffectiveSyncCycleInterval) { $s.CurrentlyEffectiveSyncCycleInterval } else { $s.AllowedSyncCycleInterval }
            $o.schedule = [pscustomobject]@{ enabled = [bool]$s.SyncCycleEnabled; staging = [bool]$s.StagingModeEnabled; running = [bool]$s.SyncCycleInProgress; every = $(if ($every) { [int]([TimeSpan]"$every").TotalMinutes } else { $null }); next = (iso $s.NextSyncCycleStartTimeInUTC); suspended = [bool]$s.SchedulerSuspended }
          } catch { $o.problem = "$($_.Exception.Message)" }
          $cloudName = $null
          try {
            $all = @(Get-ADSyncConnector)
            $cloudName = "$(($all | Where-Object { $_.Name -match ' - AAD$' } | Select-Object -First 1).Name)"
            $o.tenant = $cloudName -replace ' - AAD$', ''
            $o.domains = @($all | Where-Object { "$($_.ConnectorTypeName)$($_.Type)" -match '^AD' } | ForEach-Object { "$($_.Name)" })
          } catch { }
          try { $o.app = "$((Get-ADSyncEntraConnectorCredential).ConnectorIdentityType)" -eq 'Application' } catch { }
          try { if ($o.domains.Count) { $o.passwords = [bool]((Get-ADSyncAADPasswordSyncConfiguration -SourceConnector $o.domains[0]).Enabled) } } catch { }
          try { $o.passwordUtc = iso ((Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Directory Synchronization'; Id = 656, 657 } -MaxEvents 1 -ErrorAction Stop).TimeCreated.ToUniversalTime()) } catch { }
          try { $o.objects = [int](Get-ADSyncConnectorStatistics -ConnectorName $cloudName).TotalConnectors } catch { }
          try {
            $db = Get-ADSyncDatabaseConfiguration
            $o.database = "$($db.SqlServerName)$(if ($db.SqlInstanceName) { "\$($db.SqlInstanceName)" })"
          } catch { }
          try {
            $dir = "$((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\ADSync').ImagePath)".Trim('"') -replace '\\Bin\\.*$', ''
            $f = Get-ChildItem "$dir\Data" -Recurse -Filter '*.mdf' -ErrorAction SilentlyContinue | Sort-Object Length -Descending | Select-Object -First 1
            if ($f) { $o.databaseMb = [long]($f.Length / 1MB) }
          } catch { }
          try { $e = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Directory Synchronization'; Id = 116 } -MaxEvents 1 -ErrorAction Stop; $o.stopUtc = iso $e.TimeCreated.ToUniversalTime(); $o.stopText = "$($e.Message)" } catch { }
          $latest = @{}
          try {
            $o.runs = @(foreach ($r in Get-ADSyncRunProfileResult -NumberRequested 900 -RunStepDetails) {
              $sum = @{ a = 0; u = 0; d = 0; e = 0 }
              foreach ($p in $r.RunStepResults) { foreach ($n in 'ExportAdd', 'StageAdd') { $sum.a += [int]$p.$n }; foreach ($n in 'ExportUpdate', 'ExportRename', 'StageUpdate', 'StageRename') { $sum.u += [int]$p.$n }; foreach ($n in 'ExportDelete', 'StageDelete') { $sum.d += [int]$p.$n } }
              $key = "$($r.ConnectorName)|$($r.RunProfileName)" -replace 'Delta |Full ', ''
              if (-not $latest[$key]) { $latest[$key] = $r }
              [pscustomobject]@{ id = "$($r.RunHistoryId)"; connector = "$($r.ConnectorName)"; profile = "$($r.RunProfileName)"; start = (iso $r.StartDate); end = (iso $r.EndDate); done = [bool]$r.IsRunComplete; result = "$($r.Result)"; added = $sum.a; changed = $sum.u; removed = $sum.d }
            })
          } catch { if (-not $o.problem) { $o.problem = "$($_.Exception.Message)" } }
          # Fehler je Richtung nur aus dem letzten Lauf, ältere sind womöglich behoben.
          $known = @{}
          foreach ($r in $latest.Values) {
            if ("$($r.Result)" -notmatch 'error') { continue }
            foreach ($p in $r.RunStepResults) {
              if (-not $p.SyncErrors) { continue }
              $raw = New-Object System.Collections.ArrayList
              foreach ($v in @($p.SyncErrors)) {
                if ($v -is [string]) { [void]$raw.Add($v) } elseif ($v -is [xml] -or $v -is [System.Xml.XmlElement]) { [void]$raw.Add($v.OuterXml) }
                else { foreach ($q in $v.PSObject.Properties) { if ($q.Value -is [string] -and "$($q.Value)".TrimStart().StartsWith('<')) { [void]$raw.Add("$($q.Value)") } elseif ($q.Value -is [xml]) { [void]$raw.Add($q.Value.OuterXml) } } }
              }
              foreach ($t in $raw) {
                $o.errors += [pscustomobject]@{ run = "$($r.RunHistoryId)"; connector = "$($r.ConnectorName)"; xml = $t }
                foreach ($m in [regex]::Matches($t, '(?i)cs-guid="\{?([0-9a-f-]{36})\}?"')) { $known[$m.Groups[1].Value.ToLowerInvariant()] = $null }
              }
            }
          }
          $names = @(foreach ($g in @($known.Keys) | Select-Object -First 500) {
            try {
              $cs = Get-ADSyncCSObject -Identifier ([Guid]$g)
              $a = @{}
              if ($cs.ConnectedMVObjectId -and "$($cs.ConnectedMVObjectId)" -ne "$([Guid]::Empty)") { foreach ($v in (Get-ADSyncMVObject -Identifier $cs.ConnectedMVObjectId).Attributes) { if ("$($v.Name)" -in 'displayName', 'accountName', 'userPrincipalName', 'sourceAnchor', 'cn') { $a["$($v.Name)"] = "$(@($v.Values)[0])" } } }
              [pscustomobject]@{ id = $g; dn = "$($cs.DistinguishedName)"; type = "$($cs.ObjectType)"; display = $a.displayName; cn = $a.cn; account = $(if ($a.userPrincipalName) { $a.userPrincipalName } else { $a.accountName }); anchor = $a.sourceAnchor }
            } catch { }
          })
          $o.names = $names
        }
        [pscustomobject]$o | ConvertTo-Json -Depth 5 -Compress
        """;

    internal sealed record RawSchedule(bool Enabled, bool Staging, bool Running, int? Every, DateTimeOffset? Next, bool Suspended);
    internal sealed record RawRun(string Id, string Connector, string Profile, DateTimeOffset? Start, DateTimeOffset? End, bool Done, string Result, int Added, int Changed, int Removed);
    internal sealed record RawError(string Run, string Connector, string Xml);
    internal sealed record RawName(string Id, string? Dn, string? Type, string? Display, string? Cn, string? Account, string? Anchor);
    internal sealed record Raw(string? Version, string? CloudVersion, string Service, string CloudService, DateTimeOffset? Since, DateTimeOffset? CloudSince, RawSchedule? Schedule, string? Tenant, List<string>? Domains, bool? App, bool? Passwords, DateTimeOffset? PasswordUtc,
        string? Database, long? DatabaseMb, int? Objects, DateTimeOffset? StopUtc, string? StopText, List<RawRun>? Runs, List<RawError>? Errors, List<RawName>? Names, string? Problem);

    /// <returns>null, wenn weder Entra Connect noch Cloud Sync auf dem Server ist.</returns>
    [SupportedOSPlatform("windows")]
    public static async Task<AgentActionResult?> ReadAsync()
    {
        if (!Has(Sync) && !Has(CloudAgent)) return null;
        var r = await PowerShellRunner.RunAsync(State, timeout: TimeSpan.FromMinutes(3));
        if (r.ExitCode != 0) return new(false, r.Error.Length > 0 ? r.Error : "Entra Connect hat nicht geantwortet.");
        try { return new(true, "", JsonSerializer.Serialize(Build(PowerShellJson.Read<Raw>(r.Output)), CleanTextConverter.Web)); }
        catch (JsonException ex) { VerboseLog.Warn("Verzeichnis", $"Entra Connect {PowerShellJson.Where(ex, r.Output)}"); return new(false, "Die Antwort von Entra Connect war unvollständig. Die Stelle steht im Agent-Log."); }
    }

    [SupportedOSPlatform("windows")]
    private static bool Has(string service)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{service}");
        return key is not null;
    }

    // ---- Aufbereiten ----
    internal static EntraSyncDto Build(Raw raw)
    {
        var none = (string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        if (raw.Service == "missing") return new("cloud", none(raw.CloudVersion), raw.CloudService, raw.CloudSince);
        var runs = Cycles(raw.Runs ?? [], raw.Tenant, out var stopped);
        var errors = (raw.Errors ?? []).SelectMany(e => Errors(e.Xml, raw.Names ?? [])).DistinctBy(e => (e.Id, e.Code)).OrderByDescending(e => e.Since).Take(EntraSyncDto.MaxErrors).ToList();
        if (runs.Count > 0 && errors.Count > 0 && runs[0].Result == "errors" && runs[0].Errors == 0) runs[0] = runs[0] with { Errors = errors.Count };
        return new("connect", none(raw.Version), raw.Service, raw.Since, raw.Schedule?.Enabled, raw.Schedule?.Staging, raw.Schedule?.Running, raw.Schedule?.Every, raw.Schedule?.Next, raw.Schedule?.Suspended == true,
            none(raw.Tenant), raw.Domains, raw.App, raw.Passwords, raw.PasswordUtc, Database(raw.Database), raw.DatabaseMb, raw.Objects,
            stopped ? Stop(raw.StopText, raw.StopUtc) : null, runs, errors, none(raw.Problem) is { } p ? Explain(p) : null, raw.CloudService != "missing");
    }

    private static string? Database(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Contains("localdb", StringComparison.OrdinalIgnoreCase) ? "LocalDB" : name.Trim();

    /// <summary>
    /// Entra Connect führt je Verbindung und Schritt eine eigene Zeile. Ein Abgleich besteht aus Einlesen, Abgleichen und Übertragen: Fängt nach dem Übertragen wieder
    /// jemand an einzulesen, ist es der nächste.
    /// </summary>
    internal static List<EntraRunDto> Cycles(IReadOnlyList<RawRun> rows, string? tenant, out bool stopped)
    {
        var groups = new List<List<RawRun>>();
        var written = false;
        DateTimeOffset? last = null;
        foreach (var r in rows.Where(r => r.Start is not null).OrderBy(r => r.Start))
        {
            var reads = r.Profile.Contains("Import", StringComparison.OrdinalIgnoreCase);
            if (groups.Count == 0 || reads && written || last is { } l && r.Start - l > TimeSpan.FromMinutes(10)) { groups.Add([]); written = false; }
            groups[^1].Add(r);
            if (r.Profile.Contains("Export", StringComparison.OrdinalIgnoreCase)) written = true;
            last = r.End ?? r.Start;
        }
        groups.Reverse();
        stopped = groups.FirstOrDefault(g => g.Any(r => r.Profile.Contains("Export", StringComparison.OrdinalIgnoreCase)))?.Any(Threshold) == true;
        return [.. groups.Take(EntraSyncDto.MaxRuns).Select(g =>
        {
            // „Neu, Geändert, Entfernt“ zählt, was in Entra angekommen ist.
            var sent = g.Where(r => r.Profile.Contains("Export", StringComparison.OrdinalIgnoreCase) && (tenant is null || r.Connector.StartsWith(tenant, StringComparison.OrdinalIgnoreCase))).ToList();
            var bad = g.Where(r => r.Done && !r.Result.Equals("success", StringComparison.OrdinalIgnoreCase) && !r.Result.Contains("no-objects", StringComparison.OrdinalIgnoreCase)).ToList();
            var failed = bad.Where(r => !r.Result.StartsWith("completed", StringComparison.OrdinalIgnoreCase)).ToList();
            var open = g.Any(r => !r.Done);
            return new EntraRunDto(g[0].Id, g[0].Start!.Value, open ? null : g.Max(r => r.End), g.Any(r => r.Profile.StartsWith("Full", StringComparison.OrdinalIgnoreCase)), sent.Sum(r => r.Added), sent.Sum(r => r.Changed), sent.Sum(r => r.Removed),
                open ? "running" : failed.Count > 0 ? "failed" : bad.Count > 0 ? "errors" : "ok", 0, (failed.FirstOrDefault() ?? bad.FirstOrDefault())?.Result,
                [.. g.Select(r => new EntraStepDto(r.Profile, r.Connector, r.Start, r.End, r.Result, r.Added, r.Changed, r.Removed, 0))]);
        })];
    }

    private static bool Threshold(RawRun r) => r.Result.Contains("deletion-threshold", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\d+")] private static partial Regex Digits();
    private static EntraStopDto Stop(string? text, DateTimeOffset? at)
    {
        var numbers = Digits().Matches(text ?? "").Select(m => int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).Where(n => n > 0).Distinct().Order().ToList();
        return new(numbers.Count > 1 ? numbers[^1] : null, numbers.Count > 0 ? numbers[0] : null, at);
    }

    [GeneratedRegex(@"\[\s*(\w+)[\s:]+([^\];]+)")] private static partial Regex Conflict();

    /// <summary>
    /// Fehler eines Schritts. Der Aufbau ist nicht beschrieben und unterscheidet sich je Schritt (import-error, export-error, synchronization-error), deshalb zählt nur, was darin
    /// wirklich steht: Kennung des Objekts, Name des Fehlers und die Meldung von Entra.
    /// </summary>
    internal static IEnumerable<EntraErrorDto> Errors(string xml, IReadOnlyList<RawName> names)
    {
        XElement root;
        try { root = XElement.Parse($"<r>{Declaration().Replace(xml, "")}</r>"); } catch (System.Xml.XmlException) { yield break; }
        foreach (var e in root.Descendants().Where(x => x.Attributes().Any(a => a.Name.LocalName == "cs-guid")))
        {
            string? Of(string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } v ? v : e.Descendants().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } t ? t : null;
            var id = Of("cs-guid")!.Trim('{', '}').ToLowerInvariant();
            var known = names.FirstOrDefault(n => n.Id == id);
            var detail = Of("server-error-detail") ?? Of("extension-error-info") ?? Of("error-literal");
            var hit = Conflict().Match(detail ?? "");
            var dn = known?.Dn ?? Of("dn");
            var name = known?.Display ?? known?.Cn ?? (dn?.StartsWith("CN={", StringComparison.OrdinalIgnoreCase) == false ? DistinguishedName.Value(DistinguishedName.Split(dn)[0]) : null) ?? "Unbekanntes Objekt";
            yield return new(id, name, known?.Account, known?.Type is { } type ? type.ToLowerInvariant() switch { "user" or "person" or "inetorgperson" => AdObjectKinds.User, "group" => AdObjectKinds.Group, "contact" => AdObjectKinds.Contact, "device" or "computer" => AdObjectKinds.Computer, _ => null } : null,
                Anchor(known?.Anchor), Of("error-type") ?? Of("error-literal") ?? Of("error-code") ?? "Unbekannt", hit.Success ? hit.Groups[1].Value : null, hit.Success ? hit.Groups[2].Value.Trim() : null,
                detail is { Length: > 1500 } ? detail[..1500] + "…" : detail, DateTimeOffset.TryParse(Of("first-occurred") ?? Of("date-occurred"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at : null);
        }
    }

    [GeneratedRegex(@"<\?xml[^>]*\?>")] private static partial Regex Declaration();

    /// <summary>Den Anker bildet Entra Connect meist aus der Kennung des Objekts im Active Directory.</summary>
    private static string? Anchor(string? text)
    {
        try { return text is not null && Convert.FromBase64String(text) is { Length: 16 } bytes ? new Guid(bytes).ToString("N") : null; } catch (FormatException) { return null; }
    }

    private static string Explain(string error)
        => error.Contains("access", StringComparison.OrdinalIgnoreCase) && error.Contains("denied", StringComparison.OrdinalIgnoreCase) || error.Contains("ADSyncAdmins", StringComparison.OrdinalIgnoreCase) ? "Entra Connect lässt den Agent nicht zu. Er läuft als SYSTEM, dieses Konto muss in der lokalen Gruppe „ADSyncAdmins“ stehen."
            : error.Contains("ADSync", StringComparison.Ordinal) && error.Contains("module", StringComparison.OrdinalIgnoreCase) ? "Auf dem Server fehlt das PowerShell-Modul ADSync." : error;

    // ---- Steuern ----
    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!OperatingSystem.IsWindows() || !Has(Sync)) return new(false, "Auf diesem Gerät läuft kein Entra Connect.");
        var op = args.GetValueOrDefault("op") ?? "";
        const string busy = "$s = Get-ADSyncScheduler; if ($s.SyncCycleInProgress) { throw 'BUSY' }; if ($s.SchedulerSuspended) { throw 'SUSPENDED' }; ";
        var body = op switch
        {
            EntraOps.Delta => busy + "Start-ADSyncSyncCycle -PolicyType Delta | Out-Null",
            EntraOps.Full => busy + "Start-ADSyncSyncCycle -PolicyType Initial | Out-Null",
            EntraOps.Stop => "Stop-ADSyncSyncCycle | Out-Null",
            EntraOps.On => "Set-ADSyncScheduler -SyncCycleEnabled $true",
            EntraOps.Off => "Set-ADSyncScheduler -SyncCycleEnabled $false",
            _ => null,
        };
        if (body is null) return new(false, "Unbekannte Aktion.");
        var r = await PowerShellRunner.RunAsync("Import-Module ADSync -Verbose:$false\n" + body + "\n'ok'", timeout: TimeSpan.FromSeconds(90));
        if (r.ExitCode != 0)
            return new(false, r.Error.Contains("BUSY", StringComparison.Ordinal) ? "Gerade läuft schon ein Abgleich. Bitte warten, bis er fertig ist." : r.Error.Contains("SUSPENDED", StringComparison.Ordinal) ? "Auf dem Server ist der Assistent von Entra Connect offen. Solange gleicht er nicht ab." : Explain(r.Error));
        return new(true, op switch
        {
            EntraOps.Delta => "Der Abgleich läuft. Das Ergebnis steht gleich unter „Läufe“.", EntraOps.Full => "Der vollständige Abgleich läuft. Das kann lange dauern.", EntraOps.Stop => "Der laufende Abgleich wird angehalten.",
            EntraOps.On => "Entra Connect gleicht wieder nach Zeitplan ab.", _ => "Der Zeitplan ist angehalten. Bis du ihn wieder einschaltest, gleicht Entra Connect nichts ab.",
        });
    }
}
