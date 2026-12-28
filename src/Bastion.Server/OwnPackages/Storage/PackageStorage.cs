using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Bastion.Server.OwnPackages.Storage;

/// <summary>Eine Datei am Speicherort.</summary>
public sealed record StoredFile(string Name, long Size);

/// <summary>
/// Ein Speicherort. Dateien heißen dort nach ihrer Prüfsumme (SHA-256), Name und Version des Pakets kennt nur Bastion. Jede Methode baut ihre eigene Verbindung auf.
/// Bastion liest eine Datei immer ganz und prüft sie, erst danach bekommt ein Gerät etwas davon.
/// </summary>
public abstract class PackageStorage(StoreSettings settings, StoreSecret secret) : IDisposable
{
    protected StoreSettings Settings { get; } = settings;
    protected StoreSecret Secret { get; } = secret;
    protected static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(20);

    /// <summary>Legt die Datei ab. Bricht es ab, bleibt keine halbe Datei unter diesem Namen stehen.</summary>
    public abstract Task PutAsync(string name, Stream content, long size, CancellationToken ct);
    public abstract Task GetAsync(string name, Stream into, CancellationToken ct);
    /// <summary>Löscht die Datei. Fehlt sie, ist das kein Fehler.</summary>
    public abstract Task DeleteAsync(string name, CancellationToken ct);
    /// <returns>Größe oder null, wenn es die Datei nicht gibt.</returns>
    public abstract Task<long?> SizeAsync(string name, CancellationToken ct);
    /// <summary>Alle Dateien im Ordner, deren Name so endet (ab 0.108.0). Gibt es den Ordner noch nicht, ist die Liste leer. Unterordner zählen nicht.</summary>
    public abstract Task<IReadOnlyList<StoredFile>> ListAsync(string ending, CancellationToken ct);
    /// <returns>Freier Platz in Bytes oder null, wenn der Speicherort ihn nicht nennt.</returns>
    public virtual Task<long?> FreeAsync(CancellationToken ct) => Task.FromResult<long?>(null);
    /// <summary>Link, mit dem ein Gerät die Datei kurze Zeit direkt laden kann. null = geht hier nicht.</summary>
    public virtual string? DirectUrl(string name, TimeSpan lifetime, DateTimeOffset now) => null;
    /// <summary>Schlüssel des Servers, den der Test gesehen hat. Wird beim Speichern gemerkt.</summary>
    public string? SeenFingerprint { get; protected set; }
    public virtual void Dispose() => GC.SuppressFinalize(this);

    /// <summary>Schreibt, liest und löscht eine Testdatei.</summary>
    public async Task TestAsync(CancellationToken ct)
    {
        var name = "bastion-test-" + Guid.NewGuid().ToString("N");
        var data = RandomNumberGenerator.GetBytes(1024);
        using (var content = new MemoryStream(data)) await PutAsync(name, content, data.Length, ct);
        try
        {
            using var back = new MemoryStream();
            await GetAsync(name, back, ct);
            if (!back.ToArray().AsSpan().SequenceEqual(data)) throw new StoreException("Die Testdatei kam verändert zurück.", "Prüfe den Speicherort, dort stimmt etwas nicht.");
        }
        finally { await DeleteAsync(name, ct); }
    }

    /// <param name="localFallback">Ordner in den Daten von Bastion, wenn der lokale Ordner nicht eingebunden ist. null = dann geht es nicht.</param>
    public static PackageStorage Create(string kind, StoreSettings settings, StoreSecret secret, string? localFallback) => kind switch
    {
        StoreKinds.Local => new FolderStorage(settings, localFallback),
        StoreKinds.Nfs => new FolderStorage(settings, null),
        StoreKinds.S3 => new S3Storage(settings, secret),
        StoreKinds.WebDav => new WebDavStorage(settings, secret),
        StoreKinds.Sftp => new SftpStorage(settings, secret),
        StoreKinds.Ftps => new FtpsStorage(settings, secret),
        StoreKinds.Smb => new SmbStorage(settings, secret),
        _ => throw new StoreException("Diese Art von Speicherort gibt es nicht."),
    };

    // ---------- Gemeinsames ----------

    /// <summary>Mehr Dateien liest Bastion aus einem Ordner nicht ein.</summary>
    protected const int MaxListed = 10_000;

    protected string Path(string name) => Settings.Folder?.Replace('\\', '/').Trim('/') is { Length: > 0 } folder ? $"{folder}/{name}" : name;

    /// <summary>Ein gültiges Zertifikat oder genau das, dem der Admin vertraut hat.</summary>
    protected bool Trusted(X509Certificate? certificate, SslPolicyErrors errors, Action<string> refused)
    {
        if (certificate is null) return false;
        var fingerprint = Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));
        if (errors == SslPolicyErrors.None || fingerprint.Equals(Settings.Fingerprint, StringComparison.OrdinalIgnoreCase)) return true;
        refused(fingerprint);
        return false;
    }
    protected StoreException Untrusted(string fingerprint, Exception ex) => string.IsNullOrEmpty(Settings.Fingerprint)
        ? new("Bastion vertraut dem Zertifikat des Servers nicht.", "Bei einem selbst erstellten Zertifikat kannst du es hier ausdrücklich erlauben, wenn der Fingerabdruck stimmt.", ex) { Fingerprint = fingerprint }
        : new("Das Zertifikat des Servers hat sich geändert.", "Bastion hat nichts übertragen. Prüfe, ob das Zertifikat erneuert wurde, und erlaube es dann neu.", ex) { Fingerprint = fingerprint };

    /// <summary>Fehler der Verbindung, die bei allen Arten gleich aussehen.</summary>
    protected static StoreException? Network(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            switch (e)
            {
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain }: return new("Den Server gibt es unter diesem Namen nicht.", "Prüfe die Adresse und ob der Bastion-Server sie auflösen kann.", ex);
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }: return new("Der Server nimmt keine Verbindung an.", "Prüfe den Port und ob der Dienst dort läuft.", ex);
                case SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable } or TimeoutException: return new("Der Server antwortet nicht.", "Prüfe die Adresse und ob eine Firewall die Verbindung sperrt.", ex);
                case SocketException or EndOfStreamException: return new("Die Verbindung zum Server ist abgebrochen.", "Versuch es noch einmal.", ex);
            }
        return null;
    }
}
