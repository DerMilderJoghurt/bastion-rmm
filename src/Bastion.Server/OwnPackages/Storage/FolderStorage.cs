namespace Bastion.Server.OwnPackages.Storage;

/// <summary>Ordner im Container: „Lokal“ liegt auf dem Host, NFS bindet Docker ein.</summary>
/// <param name="fallback">Ordner in den Daten von Bastion, wenn nichts eingebunden ist. null = dann geht es nicht.</param>
public sealed class FolderStorage(StoreSettings settings, string? fallback) : PackageStorage(settings, StoreSecret.None)
{
    /// <summary>Ist der Ordner eingebunden? Sonst läge er im Container und wäre nach dem nächsten Update weg. „Lokal“ weicht auch aus, solange Bastion dort nicht schreiben darf.</summary>
    public bool Mounted { get; } = IsMounted(settings.Folder) && (fallback is null || !IsLocked(settings.Folder));
    private string Root => Mounted ? Settings.Folder! : fallback ?? throw new StoreException($"Der Ordner {Settings.Folder} ist nicht eingebunden.", "Trag ihn in der compose-Datei ein und starte den Container neu.");

    /// <summary>Unter Linux steht jeder eingebundene Ordner in /proc/self/mountinfo. Ein Unterordner davon zählt auch, das Wurzelverzeichnis nicht.</summary>
    internal static bool IsMounted(string? folder)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return false;
        if (!OperatingSystem.IsLinux()) return true;
        try { return Covers(File.ReadLines("/proc/self/mountinfo"), folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Darf Bastion dort nicht schreiben? Fehlt der Ordner auf dem Host, legt Docker ihn an, und dann gehört er root.</summary>
    internal static bool IsLocked(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        var probe = In(folder, $".bastion-{Guid.NewGuid():N}");
        try { File.Create(probe, 1, FileOptions.DeleteOnClose).Dispose(); return false; }
        catch (UnauthorizedAccessException) { return true; }
        // Schreibgeschützt eingebunden (EROFS). Ein voller Ordner bleibt der richtige.
        catch (IOException ex) { return (ex.HResult & 0xFFFF) == 30; }
    }

    /// <summary>Der Benutzer, unter dem Bastion im Container läuft.</summary>
    public static string Owner => Environment.GetEnvironmentVariable("APP_UID") ?? "1654";

    internal static bool Covers(IEnumerable<string> mounts, string folder)
    {
        var path = folder.TrimEnd('/') + "/";
        return mounts.Select(l => l.Split(' ')).Where(p => p.Length > 4).Select(p => p[4].Replace("\\040", " ")).Any(m => m != "/" && path.StartsWith(m.TrimEnd('/') + "/", StringComparison.Ordinal));
    }

    /// <summary>Wo eine Datei liegt. War der Ordner früher nicht eingebunden, liegt sie noch in den Daten von Bastion.</summary>
    public string? Find(string name)
    {
        if (Mounted && File.Exists(In(Settings.Folder!, name))) return In(Settings.Folder!, name);
        return fallback is not null && File.Exists(In(fallback, name)) ? In(fallback, name) : null;
    }
    private static string In(string root, string name) => System.IO.Path.Combine(root, name);

    public override async Task PutAsync(string name, Stream content, long size, CancellationToken ct)
    {
        var part = In(Root, name + ".teil");
        try
        {
            Directory.CreateDirectory(Root);
            await using (var file = new FileStream(part, new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Options = FileOptions.Asynchronous, PreallocationSize = size }))
            {
                await content.CopyToAsync(file, ct);
                await file.FlushAsync(ct);
                file.Flush(flushToDisk: true);
            }
            File.Move(part, In(Root, name), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Quiet(part);
            throw Explain(ex);
        }
        catch { Quiet(part); throw; }
    }

    public override async Task GetAsync(string name, Stream into, CancellationToken ct)
    {
        try
        {
            await using var file = new FileStream(Find(name) ?? throw NotThere(), new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
            await file.CopyToAsync(into, ct);
        }
        catch (UnauthorizedAccessException ex) { throw Explain(ex); }
    }
    internal static StoreException NotThere() => new("Die Datei fehlt am Speicherort.", "Lade sie noch einmal hoch.") { Missing = true };

    public override Task DeleteAsync(string name, CancellationToken ct)
    {
        try
        {
            if (Settings.Folder is { } folder && Mounted) { File.Delete(In(folder, name)); File.Delete(In(folder, name + ".teil")); }
            if (fallback is not null && Directory.Exists(fallback)) File.Delete(In(fallback, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Explain(ex); }
        return Task.CompletedTask;
    }

    public override Task<long?> SizeAsync(string name, CancellationToken ct) => Task.FromResult(Find(name) is { } path ? new FileInfo(path).Length : (long?)null);

    public override Task<IReadOnlyList<StoredFile>> ListAsync(string ending, CancellationToken ct)
    {
        try
        {
            string[] folders = [.. new[] { Root, fallback }.OfType<string>().Distinct().Where(Directory.Exists)];
            return Task.FromResult<IReadOnlyList<StoredFile>>([.. folders.SelectMany(f => new DirectoryInfo(f).EnumerateFiles()).Where(f => f.Name.EndsWith(ending, StringComparison.Ordinal)).DistinctBy(f => f.Name).Take(MaxListed).Select(f => new StoredFile(f.Name, f.Length))]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw Explain(ex); }
    }

    public override Task<long?> FreeAsync(CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(Root);
            return Task.FromResult<long?>(new DriveInfo(Root).AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult<long?>(null); }
    }

    private static void Quiet(string path) { try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    private StoreException Explain(Exception ex) => ex switch
    {
        UnauthorizedAccessException => new($"Bastion darf in {Root} nicht schreiben.", $"Der Ordner auf dem Host muss dem Benutzer {Environment.GetEnvironmentVariable("APP_UID") ?? "des Containers"} gehören, zum Beispiel mit „chown -R {Owner} {System.IO.Path.GetFileName(Settings.Folder?.TrimEnd('/'))}“.", ex),
        IOException when (ex.HResult & 0xFFFF) is 28 or 112 or 122 => new("Am Speicherort ist kein Platz mehr frei.", "Mach dort Platz oder nimm einen anderen Speicherort.", ex),
        IOException when (ex.HResult & 0xFFFF) == 30 => new($"Der Ordner {Root} ist nur zum Lesen eingebunden.", "Entferne „:ro“ in der compose-Datei und starte den Container neu.", ex),
        _ => new("Der Speicherort lässt sich nicht benutzen.", "Prüfe den Ordner auf dem Host.", ex),
    };
}
