using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>Nimmt ein Agent-Paket an, egal woher es kommt: Prüfsumme, Inhalt, Version. Danach wartet es auf die Freigabe.</summary>
public sealed class AgentImport(AgentReleases releases, ILogger<AgentImport> logger)
{
    /// <param name="expected">Prüfsumme aus vertrauenswürdiger Quelle: vom Benutzer eingefügt oder vom Herausgeber signiert.</param>
    public async Task<AgentReleaseEntity> RunAsync(BastionDbContext db, Stream body, string expected, string source, string? addedBy, CancellationToken ct)
    {
        var work = Path.Combine(releases.UploadDirectory, $".upload-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(work);
            var file = Path.Combine(work, "bundle.zip");
            await AgentPackageUpload.ReceiveAsync(body, file, expected, ct);
            var manifest = await AgentPackageUpload.ExtractAsync(file, Path.Combine(work, "files"), AppInfo.Version, ct);
            if (await db.AgentReleases.AnyAsync(r => r.Kind == AgentReleaseEntity.AgentKind && r.Version == manifest.Version, ct))
                throw new AgentPackageException($"Agent {manifest.Version} ist schon vorhanden. Eine Änderung am Agent braucht eine neue Versionsnummer.");
            if (UpdateSignature.CompareVersions(manifest.Version, AppInfo.AgentVersion) < 0)
                throw new AgentPackageException($"Agent {manifest.Version} ist älter als der aus dem Image ({AppInfo.AgentVersion}). Agents gehen nie auf eine ältere Version zurück.");

            var target = releases.DirectoryOf(manifest.Version);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true); // Rest ohne Eintrag in der Datenbank
            Directory.Move(Path.Combine(work, "files"), target);
            var release = new AgentReleaseEntity
            {
                Id = Guid.CreateVersion7(), Version = manifest.Version, Source = source, Platforms = [.. manifest.Files.Keys.Order()], Sha256 = expected,
                Notes = manifest.Notes?.Trim() is { Length: > 0 } notes ? notes[..Math.Min(notes.Length, 4000)] : null, AddedUtc = DateTimeOffset.UtcNow, AddedBy = addedBy,
            };
            db.AgentReleases.Add(release);
            await db.SaveChangesAsync(ct);
            await releases.ReloadAsync(db, ct);
            return release;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Agent-Paket nicht gespeichert");
            throw new AgentPackageException("Das Paket ließ sich nicht im Datenverzeichnis speichern. Ist genug Platz frei und das Volume /data beschreibbar?");
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
            catch (IOException ex) { logger.LogWarning("Zwischendatei {Path} nicht gelöscht: {Message}", work, ex.Message); }
        }
    }

    public async Task DeleteAsync(BastionDbContext db, AgentReleaseEntity release, CancellationToken ct)
    {
        db.AgentReleases.Remove(release);
        await db.SaveChangesAsync(ct);
        await releases.ReloadAsync(db, ct);
        try { Directory.Delete(releases.DirectoryOf(release.Version), recursive: true); }
        catch (IOException ex) { logger.LogWarning("Paket {Version} nicht vollständig gelöscht: {Message}", release.Version, ex.Message); }
    }
}
