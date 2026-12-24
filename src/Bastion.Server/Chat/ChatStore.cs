using Bastion.Server.Data;
using Bastion.Server.Tls;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Chat;

/// <param name="Image">Bildformat nach dem Inhalt, leer = kein Bild.</param>
public sealed record StoredChatFile(Guid Id, string Name, long Size, string Image);

/// <summary>
/// Dateien aus dem Chat (ab 0.70.1). Sie liegen unter ihrer Kennung im Datenordner, Name und Zugehörigkeit stehen bei der Nachricht.
/// Verschwindet die, etwa nach Ablauf der Aufbewahrung, geht beim nächsten Aufräumen auch die Datei.
/// </summary>
public sealed class ChatStore(IOptions<TlsOptions> tls, TimeProvider time, ILogger<ChatStore> logger)
{
    /// <summary>So viel bleibt auf dem Datenträger mindestens frei. Dort liegt oft auch die Datenbank.</summary>
    private const long Reserve = 512L * 1024 * 1024;

    public string Folder => Path.Combine(tls.Value.DataDirectory, "chat-files");
    private string PathOf(Guid id) => Path.Combine(Folder, id.ToString("N"));

    /// <summary>Speichert den Datenstrom. Ist er zu groß oder leer, bleibt nichts liegen.</summary>
    /// <returns>Fehlertext oder die Datei.</returns>
    public async Task<(string? Problem, StoredChatFile? File)> SaveAsync(Stream content, long? length, string? name, long max, CancellationToken ct)
    {
        var tooBig = $"Eine Datei darf höchstens {max / 1024 / 1024} MB groß sein.";
        if (length > max) return (tooBig, null);
        Directory.CreateDirectory(Folder);
        if (new DriveInfo(Path.GetFullPath(Folder)).AvailableFreeSpace < Reserve + (length ?? max)) return ("Auf dem Server ist nicht genug Platz frei.", null);
        var id = Guid.CreateVersion7();
        var path = PathOf(id);
        var done = false;
        try
        {
            long size = 0;
            var head = new byte[16];
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    if (size + read > max) return (tooBig, null);
                    if (size < head.Length) buffer.AsSpan(0, (int)Math.Min(read, head.Length - size)).CopyTo(head.AsSpan((int)size));
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    size += read;
                }
            }
            if (size == 0) return ("Die Datei ist leer.", null);
            if (length is { } expected && expected != size) return ("Die Datei kam nicht vollständig an.", null);
            done = true;
            return (null, new(id, Shared.Contracts.ChatFiles.CleanName(name), size, ImageType(head.AsSpan(0, (int)Math.Min(size, head.Length)))));
        }
        finally { if (!done) Delete(id); }
    }

    public string? Find(Guid id) => PathOf(id) is var path && File.Exists(path) ? path : null;

    public void Delete(Guid id)
    {
        try { File.Delete(PathOf(id)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning("Datei aus dem Chat nicht gelöscht: {Message}", ex.Message); }
    }

    /// <summary>
    /// Nur diese Formate zeigt der Browser an. SVG und HTML könnten Skripte enthalten. Es zählt der Inhalt, nicht die Endung.
    /// </summary>
    internal static string ImageType(ReadOnlySpan<byte> head)
        => head.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
            : head.Length >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF ? "image/jpeg"
            : head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8) ? "image/gif"
            : head.Length >= 12 && head.StartsWith("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8) ? "image/webp" : "";

    /// <summary>Belegter Platz und Anzahl.</summary>
    public (long Bytes, int Count) Usage()
    {
        try
        {
            var files = Directory.Exists(Folder) ? new DirectoryInfo(Folder).GetFiles() : [];
            return (files.Sum(f => f.Length), files.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return default; }
    }

    /// <summary>Löscht Dateien, deren Nachricht es nicht mehr gibt. Ganz neue bleiben, ihre Nachricht entsteht vielleicht gerade.</summary>
    public async Task<int> PruneAsync(BastionDbContext db, CancellationToken ct)
    {
        if (!Directory.Exists(Folder)) return 0;
        var before = time.GetUtcNow().AddHours(-1).UtcDateTime;
        var old = new DirectoryInfo(Folder).EnumerateFiles().Where(f => f.LastWriteTimeUtc < before).Select(f => Guid.TryParseExact(f.Name, "N", out var id) ? id : Guid.Empty).Where(id => id != Guid.Empty).ToList();
        var deleted = 0;
        foreach (var part in old.Chunk(1000))
        {
            var known = (await db.ChatMessages.Where(m => m.FileId != null && part.Contains(m.FileId.Value)).Select(m => m.FileId!.Value).ToListAsync(ct)).ToHashSet();
            foreach (var id in part.Where(id => !known.Contains(id))) { Delete(id); deleted++; }
        }
        if (deleted > 0) logger.LogInformation("{Count} Dateien aus gelöschten Chats entfernt", deleted);
        return deleted;
    }
}
