using System.Text;

namespace Bastion.Shared.Contracts;

/// <summary>
/// Gemeinsame Definition, was bei einem Agent-Update signiert wird. Server und Agent müssen exakt
/// dieselben Bytes bilden, sonst schlägt die Prüfung fehl.
/// </summary>
public static class UpdateSignature
{
    private const string Context = "bastion-agent-update:v1";
    private const string ToolContext = "bastion-agent-tool:v1";
    private const string SensorContext = "bastion-agent-sensor:v1";
    private const string OwnPackageContext = "bastion-own-package:v1";
    private const string SensorProgramsContext = "bastion-agent-sensor-programs:v1";

    public static byte[] Payload(string runtimeIdentifier, string version, string sha256Hex)
        => Encoding.UTF8.GetBytes($"{Context}\n{runtimeIdentifier.ToLowerInvariant()}\n{version}\n{sha256Hex.ToLowerInvariant()}");

    /// <summary>Signierte Daten eines Zusatzprogramms (eigener Kontext, damit nichts als Agent-Update durchgeht).</summary>
    public static byte[] ToolPayload(string name, string runtimeIdentifier, string version, string sha256Hex)
        => Encoding.UTF8.GetBytes($"{ToolContext}\n{name.ToLowerInvariant()}\n{runtimeIdentifier.ToLowerInvariant()}\n{version}\n{sha256Hex.ToLowerInvariant()}");

    /// <summary>Signierte Daten eines Sensors (ab Agent 0.81.0), ebenfalls mit eigenem Kontext.</summary>
    public static byte[] SensorPayload(string id, string version, string sha256Hex) => Encoding.UTF8.GetBytes($"{SensorContext}\n{id}\n{version}\n{sha256Hex.ToLowerInvariant()}");

    /// <summary>Signierte Daten der Programme eines Sensors für Agents ohne .NET (ab Agent 0.91.0), je System eine Zeile.</summary>
    public static byte[] SensorProgramsPayload(string id, string version, IReadOnlyDictionary<string, SensorProgramDto> programs)
        => Encoding.UTF8.GetBytes($"{SensorProgramsContext}\n{id}\n{version}"
            + string.Concat(programs.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"\n{p.Key} {p.Value.File.ToLowerInvariant()} {p.Value.Bytes} {p.Value.Sha256.ToLowerInvariant()} {p.Value.Size}"))));

    /// <summary>Signierter Auftrag für ein eigenes Paket (ab Agent 0.98.0): der ganze <see cref="OwnPackageOrder"/> als JSON, so wie er verschickt wird.</summary>
    public static byte[] OwnPackagePayload(string order) => Encoding.UTF8.GetBytes($"{OwnPackageContext}\n{order}");

    /// <summary>
    /// Vergleicht zwei Versionen wie "0.4.0" oder "0.4.0-ci.3". Verglichen wird nur Major.Minor.Patch;
    /// eine Vorabversion gilt als älter als dieselbe Version ohne Zusatz.
    /// </summary>
    public static int CompareVersions(string a, string b)
    {
        var (coreA, preA) = Split(a);
        var (coreB, preB) = Split(b);
        var c = coreA.CompareTo(coreB);
        if (c != 0) return c;
        if (preA == preB) return 0;
        if (preA.Length == 0) return 1;
        if (preB.Length == 0) return -1;
        return string.CompareOrdinal(preA, preB);
    }

    public static bool IsValidVersion(string? value) => value is not null && TryParseCore(value, out _);

    private static (Version Core, string Pre) Split(string value)
    {
        value = value.Split('+')[0];
        var dash = value.IndexOf('-');
        var core = dash >= 0 ? value[..dash] : value;
        var pre = dash >= 0 ? value[(dash + 1)..] : "";
        return (TryParseCore(core, out var v) ? v : new Version(0, 0, 0), pre);
    }

    private static bool TryParseCore(string value, out Version version)
    {
        value = value.Split('+')[0].Split('-')[0];
        if (Version.TryParse(value, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0)
        {
            version = parsed;
            return true;
        }
        version = new Version(0, 0, 0);
        return false;
    }
}
