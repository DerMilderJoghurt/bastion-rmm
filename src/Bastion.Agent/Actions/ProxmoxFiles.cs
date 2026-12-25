using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Bastion.Agent.Actions;

/// <summary>
/// Liest VMs und Container aus dem Cluster-Dateisystem von Proxmox VE (ab 0.84.0). Es liegt im Arbeitsspeicher, das kostet fast nichts, während jeder Aufruf
/// von pvesh erst Perl startet. Jeder Knoten sieht dort alle Gäste des Clusters. „.vmlist“ und „.rrd“ sind laut Proxmox zur Fehlersuche gedacht, ihr Aufbau
/// kann sich also ändern: Passt er nicht, fragt <see cref="Bastion.Agent.Services.GuestWatch"/> seltener über pvesh.
/// </summary>
public static partial class ProxmoxFiles
{
    private const string Root = "/etc/pve";

    [GeneratedRegex(@"^(?:pve2(?:\.\d+)?-vm|pve-vm-[\d.]+)/(\d{1,9}):([^:\n]*):([^:\n]*):([a-z]+):", RegexOptions.Multiline)]
    private static partial Regex StateLine();
    [GeneratedRegex(@"^\[([A-Za-z][A-Za-z0-9_\-]*)\]\s*$")]
    private static partial Regex Section();

    /// <param name="Version">Steigt mit jeder Änderung an der Konfiguration, auch durch einen Snapshot.</param>
    internal sealed record Guest(string Id, string Node, long Version, string? Status);
    /// <param name="Sum">Prüfsumme ohne das, was eine Sicherung nur vorübergehend einträgt.</param>
    internal sealed record Conf(int Snapshots, string Sum);

    internal static List<Guest>? Read()
    {
        try { return Parse(File.ReadAllText(Root + "/.vmlist"), File.ReadAllText(Root + "/.rrd")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <returns>null, wenn der Aufbau nicht passt oder zu keinem Gast ein Zustand dasteht.</returns>
    internal static List<Guest>? Parse(string list, string states)
    {
        try
        {
            using var doc = JsonDocument.Parse(list);
            if (!doc.RootElement.TryGetProperty("ids", out var ids) || ids.ValueKind != JsonValueKind.Object) return null;
            var status = StateLine().Matches(states).DistinctBy(m => m.Groups[1].Value).ToDictionary(m => m.Groups[1].Value, m => m.Groups[4].Value);
            var guests = new List<Guest>();
            foreach (var e in ids.EnumerateObject())
                if (e.Value.GetProperty("type").GetString() is { } type && type is ("qemu" or "lxc") && e.Value.GetProperty("node").GetString() is { } node)
                    guests.Add(new($"{type}/{e.Name}", node, e.Value.TryGetProperty("version", out var v) && v.TryGetInt64(out var n) ? n : 0, status.GetValueOrDefault(e.Name)));
            return guests.Count > 0 && guests.TrueForAll(g => g.Status is null) ? null : guests;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    /// <summary>Zahl der Snapshots und Prüfsumme der Konfiguration. Der Inhalt selbst verlässt das Gerät nicht.</summary>
    internal static Conf? Config(string node, string id)
    {
        if (id.Split('/') is not ["qemu" or "lxc", var vmid] || node.AsSpan().ContainsAny('/', '\0') || node is "." or "..") return null;
        try { return ParseConfig(File.ReadAllText($"{Root}/nodes/{node}/{(id[0] == 'q' ? "qemu-server" : "lxc")}/{vmid}.conf")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Jeder Snapshot ist ein Abschnitt „[name]“. „[PENDING]“ sind noch nicht übernommene Änderungen, „[special:…]“ gehört Proxmox, „[vzdump]“ legt eine Sicherung kurz an.</summary>
    internal static Conf ParseConfig(string text)
    {
        var (snapshots, skip, rest) = (0, false, new StringBuilder());
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith('['))
            {
                var name = Section().Match(line) is { Success: true } m ? m.Groups[1].Value : null;
                skip = name == "vzdump";
                if (name is not (null or "PENDING" or "vzdump")) snapshots++;
            }
            if (!skip && line.Length > 0 && !line.StartsWith("lock:", StringComparison.Ordinal)) rest.Append(line).Append('\n');
        }
        return new(snapshots, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rest.ToString())), 0, 12));
    }
}
