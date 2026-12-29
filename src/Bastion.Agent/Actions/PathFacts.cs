using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>Sieht für Bedingungen in Zuweisungen und Workflows nach, ob es genau genannte Dateien, Ordner und Werte der Registrierung gibt (ab 0.106.0). Inhalte von Dateien meldet er nie.</summary>
public static class PathFacts
{
    public static AgentActionResult Read(IReadOnlyDictionary<string, string> args)
    {
        string[] items;
        try { items = JsonSerializer.Deserialize<string[]>(args.GetValueOrDefault("items") ?? "[]") ?? []; }
        catch (JsonException) { return new(false, "Die Liste der Pfade ist nicht lesbar."); }
        var result = new Dictionary<string, PathFactDto>();
        foreach (var item in items.Take(PathFactDto.Max)) result[item] = One(item);
        return new(true, "", JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
    }

    internal static PathFactDto One(string item)
    {
        try
        {
            if (item.StartsWith("file|", StringComparison.Ordinal))
            {
                var path = Environment.ExpandEnvironmentVariables(item[5..]);
                // Netzwerkpfade könnten den Agent minutenlang aufhalten.
                if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return new(null, Problem: "Kein Pfad auf diesem Gerät.");
                return new(Path.Exists(path));
            }
            if (item.StartsWith("registry|", StringComparison.Ordinal)) return OperatingSystem.IsWindows() ? FromRegistry(item[9..]) : new(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or NotSupportedException) { return new(null, Problem: ex.Message); }
        return new(null, Problem: "Unbekannte Angabe.");
    }

    /// <summary>„HKLM\SOFTWARE\Firma\\Version“: Nach zwei Schrägstrichen steht der Name des Werts, ohne ihn geht es um den Schlüssel.</summary>
    [SupportedOSPlatform("windows")]
    private static PathFactDto FromRegistry(string path)
    {
        var at = path.IndexOf(@"\\", StringComparison.Ordinal);
        if (RegistryActions.Split(at < 0 ? path : path[..at]) is not { } split || split.Hive is RegistryHive.CurrentUser) return new(null, Problem: "Unbekannter Hauptschlüssel.");
        using var root = RegistryKey.OpenBaseKey(split.Hive, RegistryView.Registry64);
        using var key = root.OpenSubKey(split.SubPath);
        if (key is null) return new(false);
        if (at < 0) return new(true);
        var value = key.GetValue(path[(at + 2)..], null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return new(false);
        var text = (value switch { string[] many => string.Join(", ", many), byte[] bytes => Convert.ToHexString(bytes.AsSpan(0, Math.Min(bytes.Length, 200))), _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "" }).Replace("\0", "", StringComparison.Ordinal);
        return new(true, text.Length > PathFactDto.MaxValue ? text[..PathFactDto.MaxValue] : text);
    }
}
