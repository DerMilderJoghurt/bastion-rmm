using System.Text.Json;
using Bastion.Server.Tls;

namespace Bastion.Server.Upkeep;

/// <summary>Auftrag, beim nächsten Start eine Sicherung einzuspielen. Enthält ihren Schlüssel und verschwindet danach.</summary>
/// <param name="Rollback">Nach einem misslungenen Update: nur nötig, wenn die neue Version die Datenbank schon umgebaut hat.</param>
public sealed record RestoreOrder(Guid Id, string File, byte[] Key, string UserName, bool Rollback = false);

/// <summary>Wie das Einspielen ausging. Die Kennung kennt nur, wer es gestartet hat.</summary>
public sealed record RestoreResult(Guid Id, bool Ok, string Message, string Version, DateTimeOffset? BackupUtc, DateTimeOffset FinishedUtc, string UserName, bool Rollback, bool Logged = false);

/// <summary>Ordner der Wartung im Datenordner. Sie sind selbst nie Teil einer Sicherung.</summary>
public sealed class UpkeepFolders(TlsOptions options)
{
    public string Data { get; } = options.DataDirectory;
    public string Backups => Path.Combine(Data, BackupContent.BackupFolder);
    public string Restore => Path.Combine(Data, BackupContent.RestoreFolder);
    public string Updater => Path.Combine(Data, BackupContent.UpdaterFolder);
    public string Order => Path.Combine(Restore, "pending.json");
    /// <summary>Liegt während eines Updates bereit. Der Hilfscontainer macht daraus <see cref="Order"/>, wenn die neue Version nicht startet.</summary>
    public string Fallback => Path.Combine(Restore, "rollback.json");
    public string Result => Path.Combine(Restore, "result.json");
    public string NewFiles => Path.Combine(Restore, "files");
    public string OldFiles => Path.Combine(Restore, "old");
    /// <summary>Die alten Dateien sind beiseite, ab hier zählen nur noch die neuen.</summary>
    public string Swapped => Path.Combine(Restore, "swapped");

    /// <summary>Erst daneben schreiben, dann umbenennen: Ein Absturz lässt nie eine halbe Datei zurück. Lesen darf sie nur Bastion.</summary>
    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(path + ".tmp", options)) { JsonSerializer.Serialize(file, value); file.Flush(flushToDisk: true); }
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public static T? Load<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}
