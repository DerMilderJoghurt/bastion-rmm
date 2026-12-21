using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Services;

/// <summary>Zugangsdaten, die der Agent nach der Registrierung vom Server erhält.</summary>
/// <param name="UpdatePublicKey">
/// Öffentlicher Update-Schlüssel des Servers (Base64), beim ersten Verbinden gemerkt. Danach werden nur
/// Updates angenommen, die mit genau diesem Schlüssel signiert sind.
/// </param>
public sealed record AgentState(Guid AgentId, string AgentSecret, string ServerUrl, string? UpdatePublicKey = null);

/// <summary>Liest und schreibt state.json im Datenverzeichnis. Die Datei ist nur für SYSTEM/root lesbar.</summary>
public sealed class AgentStateStore(IOptions<AgentOptions> options, ILogger<AgentStateStore> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private string StatePath => AgentPaths.StateFile(options.Value.DataDirectory);

    public AgentState? Load()
    {
        if (!File.Exists(StatePath))
            return null;
        try
        {
            return JsonSerializer.Deserialize<AgentState>(File.ReadAllText(StatePath), JsonOptions);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "state.json ist beschädigt und wird ignoriert");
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
