using System.Security.Authentication;
using FluentFTP;
using FluentFTP.Exceptions;

namespace Bastion.Server.OwnPackages.Storage;

/// <summary>FTP mit Verschlüsselung. Bietet der Server keine an, sendet Bastion weder Kennwort noch Datei.</summary>
public sealed class FtpsStorage(StoreSettings settings, StoreSecret secret) : PackageStorage(settings, secret)
{
    private async Task<T> WithAsync<T>(Func<AsyncFtpClient, Task<T>> work, CancellationToken ct)
    {
        string? refused = null;
        var config = new FtpConfig
        {
            EncryptionMode = Settings.Implicit ? FtpEncryptionMode.Implicit : FtpEncryptionMode.Explicit, DataConnectionEncryption = true, SslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            ConnectTimeout = 20_000, ReadTimeout = 60_000, DataConnectionConnectTimeout = 20_000, DataConnectionReadTimeout = 60_000, RetryAttempts = 1, LogUserName = false, LogPassword = false, LogHost = false,
        };
        using var ftp = new AsyncFtpClient(Settings.Server!, Settings.User ?? "", Secret.Password ?? "", Settings.Port ?? StoreSettings.DefaultPort(StoreKinds.Ftps, Settings.Implicit), config);
        ftp.ValidateCertificate += (_, e) => e.Accept = Trusted(e.Certificate, e.PolicyErrors, f => refused = f);
        try
        {
            await ftp.Connect(ct);
            return await work(ftp);
        }
        catch (Exception ex) when (refused is not null && ex is not OperationCanceledException) { throw Untrusted(refused, ex); }
        catch (FtpSecurityNotAvailableException ex) { throw new StoreException("Der Server bietet keine Verschlüsselung an.", "Bastion hat das Kennwort nicht gesendet. Schalte am Server FTPS ein oder nimm SFTP.", ex); }
        catch (FtpAuthenticationException ex) { throw new StoreException("Die Anmeldung wurde abgelehnt.", "Prüfe Benutzer und Kennwort.", ex); }
        catch (Exception ex) when (ex is not (StoreException or OperationCanceledException) || ex is OperationCanceledException && !ct.IsCancellationRequested) { throw Explain(ex); }
    }

    private static StoreException Explain(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is FtpCommandException command)
                return command.CompletionCode switch
                {
                    "522" => Reuse(ex),
                    "452" or "552" => new("Am Speicherort ist kein Platz mehr frei.", "Mach dort Platz oder nimm einen anderen Speicherort.", ex),
                    "550" or "553" => new("Der Benutzer darf in diesem Ordner nicht schreiben, oder es gibt ihn nicht.", "Prüfe den Ordner und seine Rechte auf dem Server.", ex),
                    "530" => new("Die Anmeldung wurde abgelehnt.", "Prüfe Benutzer und Kennwort.", ex),
                    var code => new($"Der Server meldet einen Fehler ({code}).", "Versuch es später noch einmal.", ex),
                };
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is AuthenticationException) return new("Die verschlüsselte Verbindung kommt nicht zustande.", "Der Server braucht mindestens TLS 1.2.", ex);
        return Network(ex) ?? new("Die Verbindung zum Server klappt nicht.", "Prüfe Adresse, Port und Verschlüsselung. Eine Firewall muss auch die Ports für die Datenverbindung durchlassen.", ex);
    }

    // .NET kann die TLS-Sitzung der Steuerverbindung nicht für die Datenverbindung weiterverwenden.
    private static StoreException Reuse(Exception? ex = null) => new("Der Server verlangt für die Datenverbindung dieselbe verschlüsselte Sitzung. Das kann Bastion nicht.", "Bei vsftpd hilft die Zeile „require_ssl_reuse=NO“, andere Server haben dafür ebenfalls eine Einstellung. Oder nimm SFTP.", ex);

    private string File(string name) => $"/{Path(name)}".Replace("//", "/");

    public override Task PutAsync(string name, Stream content, long size, CancellationToken ct) => WithAsync(async ftp =>
    {
        var temporary = File(name) + ".teil";
        var status = await ftp.UploadStream(content, temporary, FtpRemoteExists.Overwrite, createRemoteDir: true, token: ct);
        if (status != FtpStatus.Success) throw ftp.LastReplies?.Any(r => r.Code == "522") == true ? Reuse() : new StoreException("Der Server hat die Datei nicht angenommen.", "Prüfe den Ordner und den freien Platz.");
        if (!await ftp.MoveFile(temporary, File(name), FtpRemoteExists.Overwrite, ct)) throw new StoreException("Der Benutzer darf Dateien auf dem Server nicht umbenennen.", "Er braucht das Recht zum Lesen, Schreiben, Umbenennen und Löschen.");
        return true;
    }, ct);

    public override Task GetAsync(string name, Stream into, CancellationToken ct) => WithAsync(async ftp =>
    {
        if (!await ftp.FileExists(File(name), ct)) throw FolderStorage.NotThere();
        if (!await ftp.DownloadStream(into, File(name), token: ct)) throw new StoreException("Die Übertragung vom Speicherort ist abgebrochen.", "Versuch es noch einmal.");
        return true;
    }, ct);

    public override Task DeleteAsync(string name, CancellationToken ct) => WithAsync(async ftp =>
    {
        foreach (var path in new[] { File(name), File(name) + ".teil" }) if (await ftp.FileExists(path, ct)) await ftp.DeleteFile(path, ct);
        return true;
    }, ct);

    public override Task<long?> SizeAsync(string name, CancellationToken ct) => WithAsync(async ftp => await ftp.FileExists(File(name), ct) ? await ftp.GetFileSize(File(name), -1, ct) : (long?)null, ct);

    public override Task<IReadOnlyList<StoredFile>> ListAsync(string ending, CancellationToken ct) => WithAsync<IReadOnlyList<StoredFile>>(async ftp =>
    {
        var folder = File("").TrimEnd('/') is { Length: > 0 } f ? f : "/";
        if (folder != "/" && !await ftp.DirectoryExists(folder, ct)) return [];
        return [.. (await ftp.GetListing(folder, ct)).Where(f => f.Type == FtpObjectType.File && f.Name.EndsWith(ending, StringComparison.Ordinal)).Take(MaxListed).Select(f => new StoredFile(f.Name, f.Size))];
    }, ct);

    // FTP hat dafür keinen gemeinsamen Befehl.
    public override Task<long?> FreeAsync(CancellationToken ct) => Task.FromResult<long?>(null);
}
