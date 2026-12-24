using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bastion.Server.Upkeep.Updater;

/// <param name="Phase">Grober Abschnitt, siehe <see cref="UpdatePhase"/>.</param>
/// <param name="Error">Gesetzt = misslungen, es läuft wieder die alte Version.</param>
/// <param name="Log">Letzte Zeilen der neuen Version, wenn sie nicht gestartet ist.</param>
/// <param name="Hint">Was in der Compose-Datei noch zu ändern ist.</param>
public sealed record UpdateState(Guid Id, string Version, string From, string Phase, int? Percent, DateTimeOffset AtUtc, string? Error = null, string? Log = null, string? Hint = null)
{
    public bool Done => Phase is UpdatePhase.Finished or UpdatePhase.Failed;
}

public static class UpdatePhase
{
    public const string Pull = "pull", Swap = "swap", Wait = "wait", Back = "back", Finished = "finished", Failed = "failed";
    public static string Text(string phase) => phase switch { Pull => "Das neue Image wird geladen", Swap => "Der Container wird getauscht", Wait => "Die neue Version startet", Back => "Die alte Version kommt zurück", _ => "Update läuft" };
}

/// <summary>Auftrag für den Tausch. Der Tauschende trägt ein, wie weit er ist, und kann nach einem Neustart des Hosts dort weitermachen.</summary>
/// <param name="Image">Image, das im neuen Container steht, zum Beispiel „…:latest“.</param>
/// <param name="ImageId">Kennung des neuen Images.</param>
/// <param name="OldImage">Vorgaben des alten Images, damit nur Eigenes in den neuen Container wandert.</param>
/// <param name="NewId">Der neue Container ist angelegt.</param>
/// <param name="Started">Er wurde schon gestartet und kann die Datenbank umgebaut haben.</param>
public sealed record Swapping(UpdateState State, string OldId, string Image, string ImageId, JsonNode? OldImage, string? Name = null, string? NewId = null, bool Started = false);

/// <summary>Über diese Dateien im Datenordner reden die alte Version, der Tausch und die neue Version miteinander.</summary>
public sealed partial class UpdaterFiles(string folder)
{
    public string State => Path.Combine(folder, "state.json");
    public string Swap => Path.Combine(folder, "swap.json");

    [GeneratedRegex(@"^\d{1,4}\.\d{1,4}\.\d{1,4}\z")]
    private static partial Regex Pattern();
    public static bool IsVersion(string? version) => version is not null && Pattern().IsMatch(version);

    /// <summary>Der Tausch läuft als root, Bastion nicht. Lesen und ersetzen können muss sie trotzdem jeder von beiden.</summary>
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".tmp";
        File.Delete(part);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        using (var file = new FileStream(part, options)) System.Text.Json.JsonSerializer.Serialize(file, value);
        File.Move(part, path, overwrite: true);
    }
}
