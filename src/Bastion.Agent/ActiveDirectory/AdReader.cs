using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Agent.Actions;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.ActiveDirectory;

/// <summary>Liest Active Directory auf einem Domänencontroller, fürs Inventar und live (ab 0.103.0).</summary>
public static partial class AdReader
{
    /// <summary>Ein Bereich wurde außerhalb des Inventars gelesen: Das nächste Inventar soll keinen älteren Stand schicken.</summary>
    internal static Action<string, AgentActionResult>? Fresh { get; set; }

    private static readonly TimeSpan Long = TimeSpan.FromMinutes(4);

    /// <summary>Ein Bereich aus <see cref="AdKinds"/>; null = gibt es auf diesem Gerät nicht.</summary>
    public static async Task<AgentActionResult?> StateAsync(string kind)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var result = await QueryAsync(kind);
        if (result is not null) VerboseLog.Step("Verzeichnis", $"{AdKinds.Title(kind)}: {(result.Ok ? $"{result.Output?.Length ?? 0} Zeichen" : result.Message)} in {clock.Elapsed.TotalSeconds:0.0} s");
        return result;
    }

    private static async Task<AgentActionResult?> QueryAsync(string kind)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (kind == AdKinds.GpoResult) return await GpoResults.ReadAsync();
        if (kind == AdKinds.Entra) return await EntraConnect.ReadAsync();
        if (!AdKinds.Domain.Contains(kind) || !LocalUserActions.IsDomainController()) return null;
        var script = kind switch { AdKinds.Base => AdScripts.Base, AdKinds.Objects => AdScripts.Objects, AdKinds.Replication => AdScripts.Replication, AdKinds.Policies => AdScripts.Policies, _ => AdScripts.Deleted };
        var r = await PowerShellRunner.RunAsync(script, new Dictionary<string, string> { ["max"] = AdKinds.MaxObjects.ToString(System.Globalization.CultureInfo.InvariantCulture) }, Long);
        if (r.ExitCode != 0) return new(false, Explain(r.Error));
        try
        {
            if (Shape(kind, r.Output) is { } output) return new(true, "", output);
            VerboseLog.Warn("Verzeichnis", $"{AdKinds.Title(kind)}: Die Liste ist leer oder hört mittendrin auf, {r.Output.Length} Zeichen insgesamt");
        }
        catch (JsonException ex) { VerboseLog.Warn("Verzeichnis", $"{AdKinds.Title(kind)}: {PowerShellJson.Where(ex, r.Output)}"); }
        return new(false, Incomplete);
    }

    private const string Incomplete = "Die Antwort des Verzeichnisses war unvollständig. Die Stelle steht im Agent-Log.";

    /// <summary>Bringt die Ausgabe des Skripts in die Form, in der sie zum Server geht.</summary>
    internal static string? Shape(string kind, string output) => kind switch
    {
        AdKinds.Base => Write(Read<AdBaseDto>(output)),
        AdKinds.Objects => AdObjectList.Build(output.Split('\n'), DateTimeOffset.UtcNow) is { } objects ? Packed.Write(objects) : null,
        AdKinds.Replication => Write(Replication(Read<RawReplication>(output))),
        AdKinds.Policies => Write(Policies(Read<RawPolicies>(output))),
        AdKinds.Deleted => Write(Deleted(Read<AdDeletedDto>(output))),
        _ => null,
    };

    private static T Read<T>(string json) => PowerShellJson.Read<T>(json);
    private static string Write<T>(T value) => JsonSerializer.Serialize(value, CleanTextConverter.Web);

    /// <summary>Häufige Meldungen der AD-Werkzeuge in einfachen Worten.</summary>
    internal static string Explain(string error)
    {
        if (error.Length == 0) return "Windows hat die Abfrage ohne Meldung abgebrochen.";
        if (error.Contains("ActiveDirectory", StringComparison.Ordinal) && (error.Contains("module", StringComparison.OrdinalIgnoreCase) || error.Contains("Modul", StringComparison.Ordinal)))
            return "Auf dem Server fehlen die AD-Werkzeuge für PowerShell. Nachrüsten: Install-WindowsFeature RSAT-AD-PowerShell";
        if (error.Contains("Active Directory Web Services", StringComparison.OrdinalIgnoreCase) || error.Contains("Active Directory-Webdienste", StringComparison.OrdinalIgnoreCase))
            return "Der Dienst „Active Directory-Webdienste“ (ADWS) antwortet nicht. Ohne ihn kann Bastion die Domäne nicht ändern. Bitte den Dienst auf dem Server starten.";
        return error;
    }

    // ---- Replikation ----
    internal sealed record RawReplication(string? Base, string? Config, List<AdReplicationLinkDto>? Links, string? Error);

    internal static AdReplicationDto Replication(RawReplication raw)
    {
        string Name(string dn) => dn.Equals(raw.Base, StringComparison.OrdinalIgnoreCase) ? "domain" : dn.Equals(raw.Config, StringComparison.OrdinalIgnoreCase) ? "config" : dn.StartsWith("CN=Schema,", StringComparison.OrdinalIgnoreCase) ? "schema"
            : dn.StartsWith("DC=DomainDnsZones,", StringComparison.OrdinalIgnoreCase) ? "domaindns" : dn.StartsWith("DC=ForestDnsZones,", StringComparison.OrdinalIgnoreCase) ? "forestdns" : dn;
        return new([.. (raw.Links ?? []).Select(l => l with { Partition = Name(l.Partition) }).OrderByDescending(l => l.Failures > 0).ThenBy(l => l.To, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.From, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => Array.IndexOf(PartitionOrder, l.Partition) is >= 0 and var i ? i : 9)], raw.Error is { } e ? Explain(e) : null);
    }
    private static readonly string[] PartitionOrder = ["domain", "config", "schema", "domaindns", "forestdns"];

    // ---- Gruppenrichtlinien ----
    internal sealed record RawPolicy(string Id, string Name, int Flags, long Version, long? Files, DateTimeOffset? Changed, DateTimeOffset? Created, List<AdTrusteeDto>? For, bool Reads, string? Wmi, string? Query, List<string>? Behind, string? Text);
    internal sealed record RawPlace(string Path, string Name, string? Link, bool Site);
    internal sealed record RawPolicies(string? Domain, List<RawPolicy>? Items, List<RawPlace>? Places);

    /// <summary>„1;3;10;45;WQL;root\CIMv2;select * from …;“ → nur die Abfragen.</summary>
    [GeneratedRegex(@"WQL;[^;]*;([^;]+);")] private static partial Regex WmiQuery();

    internal static AdPoliciesDto Policies(RawPolicies raw)
    {
        var places = (raw.Places ?? []).SelectMany(p =>
        {
            var links = AdObjectList.Links(p.Link);
            // Der Name im Baum heißt bei der Domäne „firma.example“, nicht „firma“.
            var name = p.Path.StartsWith("DC=", StringComparison.OrdinalIgnoreCase) ? DistinguishedName.Path(p.Path) : p.Name;
            return links.Select((l, i) => (l.Id, Place: new AdPolicyPlaceDto(p.Path, name, l.Enabled, l.Enforced, i + 1, links.Count, p.Site)));
        }).ToLookup(x => x.Id, x => x.Place);
        return new([.. (raw.Items ?? []).Select(p =>
        {
            var id = p.Id.Trim('{', '}').ToLowerInvariant();
            // Bit 1 schaltet den Benutzerteil aus, Bit 2 den Computerteil. Der Stand steht für beide in einer Zahl: oben Benutzer, unten Computer.
            return new AdPolicyDto(id, p.Name, (p.Flags & 2) == 0, (p.Flags & 1) == 0, (int)(p.Version & 0xFFFF), (int)(p.Version >> 16 & 0x7FFF), p.Files is { } f ? unchecked((int)f) : null, p.Changed, p.Created,
                [.. (p.For ?? []).DistinctBy(t => (t.Sid, t.Deny))], p.Reads, [.. places[id]], p.Wmi, p.Query is { } q ? string.Join("\n", WmiQuery().Matches(q).Select(m => m.Groups[1].Value)) is { Length: > 0 } found ? found : null : null,
                p.Behind is { Count: > 0 } ? p.Behind : null, p.Text);
        }).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)]);
    }

    // ---- Papierkorb ----
    private static AdDeletedDto Deleted(AdDeletedDto raw) => raw with
    {
        Items = [.. (raw.Items ?? []).Select(i => i with { Kind = AdObjectList.KindOf([i.Kind]) is { Length: > 0 } k ? k : AdObjectKinds.User, Sam = string.IsNullOrEmpty(i.Sam) ? null : i.Sam, From = string.IsNullOrEmpty(i.From) ? null : i.From })],
    };

    // ---- Einzelheiten ----
    /// <summary>Nur live: op = state (kind), detail (id) oder policy (id).</summary>
    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        var op = args.GetValueOrDefault("op");
        if (op == "state")
        {
            var kind = args.GetValueOrDefault("kind") ?? "";
            if (!AdKinds.All.Contains(kind)) return new(false, "Diesen Bereich kennt der Agent nicht.");
            if (await StateAsync(kind) is not { } state) return new(false, "Das gibt es auf diesem Gerät nicht.");
            if (state.Ok) Fresh?.Invoke(kind, state);
            return state;
        }
        if (!OperatingSystem.IsWindows() || !LocalUserActions.IsDomainController()) return new(false, "Dieses Gerät ist kein Domänencontroller.");
        if (!Guid.TryParse(args.GetValueOrDefault("id"), out var id)) return new(false, "Unbekanntes Objekt.");
        var env = new Dictionary<string, string> { ["id"] = id.ToString() };
        switch (op)
        {
            case "detail":
                var r = await PowerShellRunner.RunAsync(AdScripts.Detail, env, TimeSpan.FromSeconds(60));
                if (r.ExitCode != 0) return new(false, Explain(r.Error));
                try { return new(true, "", Write(AdDetails.Build(Read<AdDetails.Raw>(r.Output)))); }
                catch (JsonException ex) { VerboseLog.Warn("Verzeichnis", $"Einzelheiten: {PowerShellJson.Where(ex, r.Output)}"); return new(false, Incomplete); }
            case "policy":
                var report = await PowerShellRunner.RunAsync(AdScripts.PolicyReport, env, TimeSpan.FromSeconds(90));
                return report.ExitCode != 0 ? new(false, Explain(report.Error)) : new(true, "", Write(GpoReport.Parse(report.Output)));
            default: return new(false, "Unbekannte Abfrage.");
        }
    }
}
