using System.Text.Json;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Services;

/// <summary>Zugangsdaten, die der Agent nach der Registrierung vom Server erhält.</summary>
/// <param name="UpdatePublicKey">
/// Öffentlicher Update-Schlüssel des Servers (Base64), beim ersten Verbinden gemerkt. Danach werden nur
/// Updates angenommen, die mit genau diesem Schlüssel signiert sind.
/// </param>
/// <param name="ServerUrl">Adresse, über die der Agent zuletzt verbunden war.</param>
/// <param name="Addresses">Adressen des Servers, die Hauptadresse zuerst (ab 0.107.0), siehe <see cref="AddressBook"/>.</param>
/// <param name="ServerCertificate">Fingerabdruck des Zertifikats, das der Server zuletzt nachgewiesen hat (ab 0.108.0), siehe <see cref="ServerCertificateValidator"/>.</param>
public sealed record AgentState(Guid AgentId, string AgentSecret, string ServerUrl, string? UpdatePublicKey = null, IReadOnlyList<string>? Addresses = null, string? ServerCertificate = null);

/// <summary>Liest und schreibt state.json im Datenverzeichnis. Die Datei ist nur für SYSTEM/root lesbar.</summary>
public sealed class AgentStateStore(IOptions<AgentOptions> options, ILogger<AgentStateStore> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private string StatePath => AgentPaths.StateFile(options.Value.DataDirectory);

    public AgentState? Load() => Read(StatePath);

    private AgentState? Read(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            return JsonSerializer.Deserialize<AgentState>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "{File} ist beschädigt und wird ignoriert", Path.GetFileName(path));
            return null;
        }
    }

    public void Save(AgentState state)
    {
        Directory.CreateDirectory(options.Value.DataDirectory);
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, JsonOptions));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(tmp, StatePath, overwrite: true);
    }

    public void Delete()
    {
        if (File.Exists(StatePath))
            File.Delete(StatePath);
    }
}
