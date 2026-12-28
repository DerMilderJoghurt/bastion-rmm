using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace Bastion.Server.OwnPackages.Storage;

/// <summary>SFTP über SSH. Den Schlüssel des Servers merkt sich Bastion beim ersten Test. Passt er später nicht, geht weder Kennwort noch Datei hinaus.</summary>
public sealed class SftpStorage(StoreSettings settings, StoreSecret secret) : PackageStorage(settings, secret)
{
    private async Task<T> WithAsync<T>(Func<SftpClient, Task<T>> work, CancellationToken ct)
    {
        var changed = false;
        AuthenticationMethod login;
        try
        {
            login = Settings.ByKey ? new PrivateKeyAuthenticationMethod(Settings.User!, new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(Secret.Key ?? "")), string.IsNullOrEmpty(Secret.Passphrase) ? null : Secret.Passphrase))
                : new PasswordAuthenticationMethod(Settings.User!, Secret.Password ?? "");
        }
        catch (Exception ex) when (ex is SshException or CryptographicException or InvalidOperationException or FormatException or ArgumentException or NotSupportedException)
        { throw new StoreException("Der private Schlüssel lässt sich nicht lesen.", "Bastion braucht einen Schlüssel im Format OpenSSH oder PEM. Prüfe auch das Kennwort des Schlüssels.", ex); }

        using var client = new SftpClient(new Renci.SshNet.ConnectionInfo(Settings.Server!, Settings.Port ?? 22, Settings.User!, login) { Timeout = ConnectTimeout });
        client.OperationTimeout = TimeSpan.FromMinutes(2);
        client.HostKeyReceived += (_, e) =>
        {
            SeenFingerprint = "SHA256:" + e.FingerPrintSHA256;
            e.CanTrust = string.IsNullOrEmpty(Settings.Fingerprint) || Settings.Fingerprint == SeenFingerprint;
            changed = !e.CanTrust;
        };
        try
        {
            await client.ConnectAsync(ct);
            return await work(client);
        }
        catch (SshException ex) when (changed) { throw new StoreException("Der Fingerabdruck des Servers hat sich geändert.", "Bastion hat nichts übertragen. Prüfe, ob der Server neu aufgesetzt wurde, und übernimm dann den neuen Fingerabdruck.", ex) { Fingerprint = SeenFingerprint }; }
        catch (SshAuthenticationException ex) { throw new StoreException("Die Anmeldung wurde abgelehnt.", Settings.ByKey ? "Prüfe den Benutzer und ob der Schlüssel auf dem Server hinterlegt ist." : "Prüfe Benutzer und Kennwort.", ex); }
        catch (SftpPermissionDeniedException ex) { throw new StoreException("Der Benutzer darf in diesem Ordner nicht schreiben.", "Prüfe die Rechte des Ordners auf dem Server.", ex); }
        catch (SftpPathNotFoundException ex) { throw new StoreException("Den Ordner gibt es auf dem Server nicht.", "Prüfe den Ordner.", ex); }
        catch (SshOperationTimeoutException ex) { throw new StoreException("Der Server antwortet nicht.", "Prüfe die Adresse und ob eine Firewall die Verbindung sperrt.", ex); }
        catch (Exception ex) when (ex is SshException or System.Net.Sockets.SocketException or ObjectDisposedException && !ct.IsCancellationRequested)
        { throw Network(ex) ?? new StoreException("Die Verbindung zum Server klappt nicht.", "Prüfe, ob dort SFTP läuft und nicht nur FTP.", ex); }
    }

    /// <summary>Ein Ordner mit „/“ vorn gilt ab der Wurzel, sonst ab dem Ordner des Benutzers.</summary>
    private string Folder => Settings.Folder?.Trim() is { Length: > 0 } f ? f.TrimEnd('/') is { Length: > 0 } t ? t : "/" : ".";
    private string File(string name) => Folder == "/" ? "/" + name : $"{Folder}/{name}";

    public override Task PutAsync(string name, Stream content, long size, CancellationToken ct) => WithAsync(async sftp =>
    {
        var folder = Folder.StartsWith('/') ? "/" : "";
        foreach (var part in Folder.Split('/').Where(p => p is { Length: > 0 } and not "."))
        {
            folder += (folder is "" or "/" ? "" : "/") + part;
            if (!await sftp.ExistsAsync(folder, ct)) await sftp.CreateDirectoryAsync(folder, ct);
        }
        var temporary = File(name) + ".teil";
        try
        {
            await sftp.UploadFileAsync(content, temporary, ct);
            if (await sftp.ExistsAsync(File(name), ct)) await sftp.DeleteFileAsync(File(name), ct);
            await sftp.RenameFileAsync(temporary, File(name), ct);
        }
        catch when (sftp.IsConnected) { try { sftp.DeleteFile(temporary); } catch (SshException) { } throw; }
        return true;
    }, ct);

    public override Task GetAsync(string name, Stream into, CancellationToken ct) => WithAsync(async sftp =>
    {
        if (!await sftp.ExistsAsync(File(name), ct)) throw FolderStorage.NotThere();
        await sftp.DownloadFileAsync(File(name), into, ct);
        return true;
    }, ct);

    public override Task DeleteAsync(string name, CancellationToken ct) => WithAsync(async sftp =>
    {
        foreach (var path in new[] { File(name), File(name) + ".teil" }) if (await sftp.ExistsAsync(path, ct)) await sftp.DeleteFileAsync(path, ct);
        return true;
    }, ct);

    public override Task<long?> SizeAsync(string name, CancellationToken ct) => WithAsync(async sftp => await sftp.ExistsAsync(File(name), ct) ? (await sftp.GetAttributesAsync(File(name), ct)).Size : (long?)null, ct);

    public override Task<IReadOnlyList<StoredFile>> ListAsync(string ending, CancellationToken ct) => WithAsync<IReadOnlyList<StoredFile>>(async sftp =>
    {
        if (!await sftp.ExistsAsync(Folder, ct)) return [];
        List<StoredFile> found = [];
        await foreach (var f in sftp.ListDirectoryAsync(Folder, ct)) if (f.IsRegularFile && f.Name.EndsWith(ending, StringComparison.Ordinal) && found.Count < MaxListed) found.Add(new(f.Name, f.Length));
        return found;
    }, ct);

    public override Task<long?> FreeAsync(CancellationToken ct) => WithAsync(async sftp =>
    {
        // Eine Erweiterung von OpenSSH, andere Server kennen sie nicht.
        try { var s = await sftp.GetStatusAsync(Folder, ct); return (long?)(s.AvailableBlocks * s.BlockSize); }
        catch (Exception ex) when (ex is NotSupportedException or SshException) { return null; }
    }, ct);
}
