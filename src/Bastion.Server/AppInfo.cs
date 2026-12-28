using System.Reflection;

namespace Bastion.Server;

/// <summary>Angaben zur laufenden Server-Version für die Weboberfläche.</summary>
public static class AppInfo
{
    /// <summary>Installierte Version ohne Build-Metadaten, z. B. "0.2.0" oder "0.2.0-ci.42".</summary>
    public static string Version { get; } = ReadVersion(typeof(AppInfo).Assembly);

    /// <summary>Version der mitgelieferten Agent-Pakete aus AgentVersion.props (ab 0.48.0 unabhängig vom Server).</summary>
    public static string AgentVersion { get; } = Metadata("AgentVersion")!;

    /// <summary>Tag, an dem dieser Server gebaut wurde (ab 0.98.0).</summary>
    public static DateOnly? BuiltOn { get; } = DateOnly.TryParseExact(Metadata("BuiltOn"), "yyyy-MM-dd", out var day) ? day : null;

    private static string? Metadata(string key) => typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;

    internal static string ReadVersion(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // Das SDK hängt den Commit als "+<hash>" an; der gehört nicht in die Anzeige.
            var plus = informational.IndexOf('+');
            return plus >= 0 ? informational[..plus] : informational;
        }
        return assembly.GetName().Version?.ToString(3) ?? "unbekannt";
    }
}
