using Bastion.Shared.Contracts;

namespace Bastion.Agent.Channels;

/// <summary>
/// Ganze Ordner hochladen: Unterordner anlegen und vorhandene Dateien finden. Die Pfade kommen aus dem Browser, deshalb wird jeder
/// Teil einzeln geprüft. Verknüpfungen auf andere Orte zählen nicht als Unterordner, sonst landete etwas außerhalb des Ziels.
/// </summary>
internal static class FolderUpload
{
    /// <summary>Ganzer Pfad zu „a/b/c“ unterhalb von <paramref name="root"/>.</summary>
    public static string Inside(string root, string sub)
    {
        if (!RemoteFilesProtocol.IsInside(sub)) throw new ArgumentException("Ungültiger Pfad.");
        var path = root;
        foreach (var part in sub.Split('/'))
        {
            path = Path.Combine(path, FilesChannel.SafeName(part));
            // Windows lässt Punkte am Ende weg, der Ordner hieße dann anders als gedacht.
            if (OperatingSystem.IsWindows() && part.TrimEnd().EndsWith('.')) throw new ArgumentException("Ungültiger Name.");
            if (new DirectoryInfo(path) is { Exists: true, LinkTarget: not null })
                throw new IOException($"„{part}“ ist auf dem Gerät eine Verknüpfung auf einen anderen Ort. Dorthin lädt Bastion nichts hoch.");
        }
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(path).StartsWith(prefix, StringComparison.Ordinal)) throw new ArgumentException("Ungültiger Pfad.");
        return path;
    }

    /// <summary>Die Dateien aus <paramref name="files"/>, die es schon gibt. Dir = true, wenn dort ein Ordner steht.</summary>
    public static List<FileEntry> Existing(string root, IReadOnlyList<string> folders, IReadOnlyList<string> files, CancellationToken ct)
    {
        if (!Directory.Exists(root)) throw new IOException("Zielordner nicht gefunden.");
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(Inside(root, folder))) throw new IOException($"„{folder}“ ist auf dem Gerät eine Datei und kein Ordner.");
        }
        var found = new List<FileEntry>();
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            string path;
            // Ungültige Namen meldet das Hochladen der einen Datei, die anderen gehen trotzdem.
            try { path = Inside(root, file); } catch (Exception ex) when (ex is ArgumentException or IOException) { continue; }
            if (Directory.Exists(path)) found.Add(new FileEntry(file, true, 0, null));
            else if (new FileInfo(path) is { Exists: true } info) found.Add(new FileEntry(file, false, info.Length, info.LastWriteTimeUtc));
        }
        return found;
    }

    /// <summary>Legt fehlende Unterordner an, Eltern zuerst. Ergebnis = Zahl der neuen.</summary>
    public static int Create(string root, IReadOnlyList<string> folders, CancellationToken ct)
    {
        if (!Directory.Exists(root)) throw new IOException("Zielordner nicht gefunden.");
        var made = 0;
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            var parts = folder.Split('/');
            for (var i = 1; i <= parts.Length; i++)
            {
                var path = Inside(root, string.Join('/', parts.Take(i)));
                if (Directory.Exists(path)) continue;
                Directory.CreateDirectory(path);
                made++;
            }
        }
        return made;
    }
}
