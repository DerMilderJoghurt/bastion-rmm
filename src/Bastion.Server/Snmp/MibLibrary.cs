using System.IO.Compression;
using Bastion.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Snmp;

/// <summary>Die hochgeladenen MIBs (ab 0.70.4). Sie gelten für alle Kunden und liegen eingelesen im Arbeitsspeicher.</summary>
public sealed class MibLibrary(TimeProvider time, ILogger<MibLibrary> logger)
{
    public const int MaxModules = 1000, MaxFiles = 500, MaxRequest = 60 * 1024 * 1024;
    private const long MaxUnpacked = 100L * 1024 * 1024;
    /// <summary>So lange darf eine Datei zum Einlesen brauchen.</summary>
    private static readonly TimeSpan ParseLimit = TimeSpan.FromSeconds(10);

    /// <summary>Was aus einer hochgeladenen Datei wurde.</summary>
    /// <param name="Module">Gelesenes Modul, null bei einem Fehler.</param>
    public sealed record Upload(string File, string? Module, string? Error = null);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, MibModule> _modules = new(StringComparer.Ordinal);
    private volatile MibIndex? _index;

    public MibIndex Index => _index ??= new([]);

    public async Task LoadAsync(BastionDbContext db, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Dictionary<string, MibModule> modules = new(StringComparer.Ordinal);
            await foreach (var row in db.Mibs.AsNoTracking().OrderBy(m => m.Module).AsAsyncEnumerable().WithCancellation(ct))
                try { foreach (var m in Read(row.Text)) if (m.Name == row.Module) modules[m.Name] = m; }
                catch (MibException ex) { logger.LogWarning("MIB {Module} nicht lesbar: {Message}", row.Module, ex.Message); }
            (_modules, _index) = (modules, new(modules.Values));
        }
        finally { _gate.Release(); }
    }

    private static IReadOnlyList<MibModule> Read(string text)
    {
        using var limit = new CancellationTokenSource(ParseLimit);
        try { return MibParser.Parse(text, limit.Token); }
        catch (OperationCanceledException) { throw new MibException("Das Einlesen hat zu lange gedauert."); }
    }

    /// <summary>Nimmt Dateien und ZIP-Archive an. Gibt es ein Modul schon, bleibt es, bis jemand das Ersetzen bestätigt hat.</summary>
    /// <returns>Gelesene Dateien und die Module, die es schon gibt.</returns>
    public async Task<(IReadOnlyList<Upload> Files, IReadOnlyList<string> Existing)> AddAsync(BastionDbContext db, IEnumerable<(string Name, Func<Stream> Open)> files, bool replace, string user, CancellationToken ct)
    {
        List<Upload> results = [];
        Dictionary<string, (string File, MibModule Module)> found = new(StringComparer.Ordinal);
        foreach (var (name, open) in files)
            foreach (var (file, bytes, error) in Texts(name, open))
            {
                ct.ThrowIfCancellationRequested();
                if (error is not null) { results.Add(new(file, null, error)); continue; }
                try { foreach (var m in Read(MibParser.Decode(bytes))) { found[m.Name] = (file, m); results.Add(new(file, m.Name)); } }
                // In einem Archiv liegt oft auch eine Anleitung. Die ist kein Fehler.
                catch (MibException ex) { if (file == name) results.Add(new(file, null, ex.Message)); }
            }
        if (results.Count == 0) return ([new("", null, "In den Dateien steckt keine MIB.")], []);
        await _gate.WaitAsync(ct);
        try
        {
            var names = found.Keys.ToList();
            var rows = await db.Mibs.Where(m => names.Contains(m.Module)).ToDictionaryAsync(m => m.Module, ct);
            // Dieselbe Datei noch einmal ist keine Rückfrage wert.
            var existing = rows.Values.Where(r => r.Text != found[r.Module].Module.Text).Select(r => r.Module).Order(StringComparer.Ordinal).ToList();
            if (existing.Count > 0 && !replace) return (results, existing);
            if (await db.Mibs.CountAsync(ct) + found.Count - rows.Count > MaxModules) return ([new("", null, $"Mehr als {Numbers.De(MaxModules)} Module nimmt Bastion nicht an.")], []);
            foreach (var (module, (file, parsed)) in found)
            {
                if (!rows.TryGetValue(module, out var row)) db.Mibs.Add(row = new() { Module = module });
                (row.FileName, row.Text, row.UploadedBy, row.UploadedUtc) = (file.Length > 200 ? file[..200] : file, parsed.Text, user, time.GetUtcNow());
            }
            await db.SaveChangesAsync(ct);
            var modules = new Dictionary<string, MibModule>(_modules, StringComparer.Ordinal);
            foreach (var (module, (_, parsed)) in found) modules[module] = parsed;
            (_modules, _index) = (modules, new(modules.Values));
            return (results, []);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Die Dateien selbst oder, bei einem Archiv, was darin liegt. Pfade aus dem Archiv zählen nicht, geschrieben wird nichts.</summary>
    private static IEnumerable<(string File, byte[] Bytes, string? Error)> Texts(string name, Func<Stream> open)
    {
        using var stream = open();
        var head = new byte[4];
        var read = stream.ReadAtLeast(head, 4, throwOnEndOfStream: false);
        stream.Position = 0;
        if (read < 4 || head is not [0x50, 0x4B, 3, 4])
        {
            if (stream.Length > MibParser.MaxBytes) { yield return (name, [], $"Die Datei ist größer als {MibParser.MaxBytes / 1024 / 1024} MB."); yield break; }
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            yield return (name, copy.ToArray(), null);
            yield break;
        }
        ZipArchive? zip = null;
        try { zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { }
        if (zip is null) { yield return (name, [], "Das ZIP-Archiv ist beschädigt."); yield break; }
        using (zip)
        {
            var (count, total) = (0, 0L);
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                if (++count > MaxFiles) { yield return (name, [], $"Aus dem Archiv zählen nur die ersten {MaxFiles} Dateien."); yield break; }
                byte[]? bytes = null;
                try { bytes = Limited(entry); }
                catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { }
                if (bytes is null) continue;
                if ((total += bytes.Length) > MaxUnpacked) { yield return (name, [], "Das Archiv ist ausgepackt zu groß."); yield break; }
                // Bilder, Programme und PDF haben Nullbytes, Text nicht.
                if (bytes.AsSpan(0, Math.Min(bytes.Length, 4096)).Contains((byte)0)) continue;
                yield return (entry.Name, bytes, null);
            }
        }
    }

    /// <summary>Die Größe im Archiv kann gelogen sein, deshalb zählt, was wirklich herauskommt. null = zu groß.</summary>
    private static byte[]? Limited(ZipArchiveEntry entry)
    {
        using var source = entry.Open();
        using var copy = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = source.Read(buffer)) > 0)
        {
            if (copy.Length + n > MibParser.MaxBytes) return null;
            copy.Write(buffer, 0, n);
        }
        return copy.ToArray();
    }

    public async Task<bool> RemoveAsync(BastionDbContext db, string module, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await db.Mibs.Where(m => m.Module == module).ExecuteDeleteAsync(ct) == 0) return false;
            var modules = new Dictionary<string, MibModule>(_modules, StringComparer.Ordinal);
            modules.Remove(module);
            (_modules, _index) = (modules, new(modules.Values));
            return true;
        }
        finally { _gate.Release(); }
    }
}
