namespace Bastion.Agent;

/// <summary>Standardpfade des Agents je Betriebssystem.</summary>
public static class AgentPaths
{
    public static string DefaultDataDirectory()
    {
        var overridden = Environment.GetEnvironmentVariable("BASTION_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(overridden))
            return overridden;

        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BastionRMM");
        if (OperatingSystem.IsMacOS())
            return "/Library/Application Support/BastionRMM";
        return "/var/lib/bastion-agent";
    }

    /// <summary>Vom Installer geschriebene Konfiguration (ServerUrl, EnrollmentToken).</summary>
    public static string ConfigFile(string dataDirectory) => Path.Combine(dataDirectory, "config.json");

    /// <summary>Vom Agent selbst verwaltete Zugangsdaten nach der Registrierung.</summary>
    public static string StateFile(string dataDirectory) => Path.Combine(dataDirectory, "state.json");

    /// <summary>Bleibt nach einer Deinstallation am Gerät als Einziges zurück: die letzte state.json, für das Wiedererkennen (ab 0.65.0).</summary>
    public static string PreviousStateFile(string dataDirectory) => Path.Combine(dataDirectory, "previous.json");
}
