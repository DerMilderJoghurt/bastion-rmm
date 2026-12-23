namespace Bastion.Agent.Remote.Background;

/// <summary>Dateien, die ein Techniker zum Ausführen auf das Gerät kopiert. Der Ordner gehört dem Agent, normale Benutzer kommen nicht heran.</summary>
internal static class TemporaryFiles
{
    public static string Folder => Path.Combine(AgentPaths.DefaultDataDirectory(), "background", "files");

    /// <summary>Nur Dateien in diesem Ordner darf der Agent nach dem Ausführen löschen.</summary>
    public static bool Contains(string path)
        => string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(Folder), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static void Delete(string path)
    {
        if (!Contains(path)) return;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try { File.Delete(path); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(1000); }
        }
    }

    /// <summary>Was länger als einen Tag liegt, braucht niemand mehr.</summary>
    public static void Prepare()
    {
        Directory.CreateDirectory(Folder);
        foreach (var file in Directory.EnumerateFiles(Folder).Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)))
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
