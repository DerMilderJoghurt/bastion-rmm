using System.Text.Json;
using Bastion.Shared.Contracts;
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

    private string PreviousPath => AgentPaths.PreviousStateFile(options.Value.DataDirectory);

    public AgentState? Load() => Read(StatePath);

    /// <summary>
    /// Zugangsdaten von vor der letzten Deinstallation, aber nur für denselben Server: Ein anderer darf das Geheimnis nicht erfahren.
    /// </summary>
    public PreviousRegistration? LoadPrevious(Uri serverUrl)
    {
        try
        {
            return Read(PreviousPath) is { AgentSecret.Length: > 0 } state
                   && Uri.TryCreate(state.ServerUrl, UriKind.Absolute, out var before)
                   && Uri.Compare(before, serverUrl, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
                ? new PreviousRegistration(state.AgentId, state.AgentSecret) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Frühere Zugangsdaten nicht lesbar: {Message}", ex.Message);
            return null;
        }
    }

    /// <summary>Nach der Registrierung gelten nur noch die neuen Zugangsdaten.</summary>
    public void ForgetPrevious()
    {
        try { File.Delete(PreviousPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Frühere Zugangsdaten nicht gelöscht: {Message}", ex.Message); }
    }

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
