using System.Net;
using System.Net.Sockets;
using SMBLibrary;
using SMBLibrary.Client;
using FileAttributes = SMBLibrary.FileAttributes;

namespace Bastion.Server.OwnPackages.Storage;

/// <summary>Windows-Freigabe oder NAS. Bastion spricht SMB 2 und 3 selbst, der Container muss nichts einbinden. SMB 1 kann diese Klasse nicht.</summary>
public sealed class SmbStorage(StoreSettings settings, StoreSecret secret) : PackageStorage(settings, secret)
{
    private Task<T> WithAsync<T>(Func<SMB2Client, ISMBFileStore, T> work, CancellationToken ct) => Task.Run(async () =>
    {
        IPAddress address;
        try { address = IPAddress.TryParse(Settings.Server, out var ip) ? ip : (await Dns.GetHostAddressesAsync(Settings.Server!, ct)).OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).First(); }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException) { throw Network(ex) ?? new StoreException("Den Server gibt es unter diesem Namen nicht.", "Prüfe die Adresse.", ex); }
        var client = new SMB2Client();
        bool connected;
        try { connected = client.Connect(address, SMBTransportType.DirectTCPTransport); }
        catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException) { throw Network(ex) ?? new StoreException("Die Verbindung zum Server klappt nicht.", "Prüfe, ob er SMB 2 oder neuer kann.", ex); }
        if (!connected) throw new StoreException("Der Server nimmt keine Verbindung an.", "Prüfe die Adresse, den Port 445 und ob der Server SMB 2 oder neuer kann.");
        try
        {
            Check(client.Login(Settings.Domain ?? "", Settings.User ?? "", Secret.Password ?? ""), "Anmelden");
            var store = client.TreeConnect(Settings.Share!, out var status);
            Check(status, "Freigabe");
            try { return work(client, store); }
            finally { store.Disconnect(); client.Logoff(); }
        }
        catch (Exception ex) when (ex is SocketException or IOException or InvalidDataException or InvalidOperationException && !ct.IsCancellationRequested) { throw Network(ex) ?? new StoreException("Die Verbindung zum Server ist abgebrochen.", "Versuch es noch einmal.", ex); }
        finally { client.Disconnect(); }
    }, ct);

    private static void Check(NTStatus status, string step)
    {
        if (status == NTStatus.STATUS_SUCCESS) return;
        throw status switch
        {
            NTStatus.STATUS_LOGON_FAILURE or NTStatus.STATUS_WRONG_PASSWORD => new StoreException("Die Anmeldung wurde abgelehnt.", "Prüfe Benutzer, Kennwort und Domäne."),
            NTStatus.STATUS_ACCOUNT_DISABLED or NTStatus.STATUS_ACCOUNT_LOCKED_OUT or NTStatus.STATUS_ACCOUNT_RESTRICTION or NTStatus.STATUS_PASSWORD_EXPIRED or NTStatus.STATUS_PASSWORD_MUST_CHANGE or NTStatus.STATUS_LOGON_TYPE_NOT_GRANTED
                => new StoreException("Mit diesem Konto geht die Anmeldung gerade nicht.", "Es ist gesperrt, deaktiviert oder das Kennwort ist abgelaufen."),
            NTStatus.STATUS_BAD_NETWORK_NAME => new StoreException("Diese Freigabe gibt es auf dem Server nicht.", "Prüfe den Namen nach dem Server."),
            NTStatus.STATUS_ACCESS_DENIED => new StoreException("Der Server verweigert den Zugriff.", "Der Benutzer braucht auf der Freigabe und im Ordner das Recht zum Ändern."),
            NTStatus.STATUS_DISK_FULL => new StoreException("Am Speicherort ist kein Platz mehr frei.", "Mach dort Platz oder nimm einen anderen Speicherort."),
            NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE => FolderStorage.NotThere(),
            _ => new StoreException($"Der Server meldet beim Schritt „{step}“ einen Fehler ({status}).", "Versuch es später noch einmal."),
        };
    }

    private string File(string name) => Path(name).Replace('/', '\\');

    private static object? Open(ISMBFileStore store, string path, AccessMask access, CreateDisposition disposition, CreateOptions options, bool optional = false)
    {
        var status = store.CreateFile(out var handle, out _, path, access | AccessMask.SYNCHRONIZE, FileAttributes.Normal, ShareAccess.Read, disposition, options | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);
        if (optional && status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE) return null;
        Check(status, "Öffnen");
        return handle;
    }

    private static void Remove(ISMBFileStore store, string path)
    {
        if (Open(store, path, AccessMask.DELETE, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE, optional: true) is not { } handle) return;
        try { Check(store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true }), "Löschen"); }
        finally { store.CloseFile(handle); }
    }

    public override Task PutAsync(string name, Stream content, long size, CancellationToken ct) => WithAsync((client, store) =>
    {
        var folder = "";
        foreach (var part in (Settings.Folder ?? "").Split('/', '\\').Where(p => p.Length > 0))
        {
            folder += (folder.Length > 0 ? "\\" : "") + part;
            store.CloseFile(Open(store, folder, (AccessMask)DirectoryAccessMask.FILE_LIST_DIRECTORY, CreateDisposition.FILE_OPEN_IF, CreateOptions.FILE_DIRECTORY_FILE));
        }
        var temporary = File(name) + ".teil";
        var handle = Open(store, temporary, AccessMask.GENERIC_WRITE | AccessMask.DELETE, CreateDisposition.FILE_OVERWRITE_IF, CreateOptions.FILE_NON_DIRECTORY_FILE)!;
        var done = false;
        try
        {
            var buffer = new byte[Math.Min((int)client.MaxWriteSize, 1024 * 1024)];
            var at = 0L;
            while (content.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) is > 0 and var n)
            {
                ct.ThrowIfCancellationRequested();
                for (var sent = 0; sent < n;)
                {
                    Check(store.WriteFile(out var written, handle, at, sent == 0 && n == buffer.Length ? buffer : buffer[sent..n]), "Schreiben");
                    if (written <= 0) throw new StoreException("Der Server nimmt keine Daten mehr an.", "Prüfe den freien Platz.");
                    (sent, at) = (sent + written, at + written);
                }
            }
            Check(store.SetFileInformation(handle, new FileRenameInformationType2 { FileName = File(name), ReplaceIfExists = true }), "Umbenennen");
            done = true;
        }
        finally
        {
            store.CloseFile(handle);
            if (!done) try { Remove(store, temporary); } catch (Exception ex) when (ex is StoreException or IOException or SocketException or InvalidOperationException) { }
        }
        return true;
    }, ct);

    public override Task GetAsync(string name, Stream into, CancellationToken ct) => WithAsync((client, store) =>
    {
        var handle = Open(store, File(name), AccessMask.GENERIC_READ, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE)!;
        try
        {
            var block = (int)Math.Min(client.MaxReadSize, 1024 * 1024);
            for (var at = 0L; ;)
            {
                ct.ThrowIfCancellationRequested();
                var status = store.ReadFile(out var data, handle, at, block);
                if (status == NTStatus.STATUS_END_OF_FILE || data is null or { Length: 0 } && status == NTStatus.STATUS_SUCCESS) return true;
                Check(status, "Lesen");
                into.Write(data!);
                at += data!.Length;
            }
        }
        finally { store.CloseFile(handle); }
    }, ct);

    public override Task DeleteAsync(string name, CancellationToken ct) => WithAsync((_, store) =>
    {
        Remove(store, File(name));
        Remove(store, File(name) + ".teil");
        return true;
    }, ct);

    public override Task<long?> SizeAsync(string name, CancellationToken ct) => WithAsync((_, store) =>
    {
        if (Open(store, File(name), (AccessMask)FileAccessMask.FILE_READ_ATTRIBUTES, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE, optional: true) is not { } handle) return (long?)null;
        try
        {
            Check(store.GetFileInformation(out var info, handle, FileInformationClass.FileStandardInformation), "Größe");
            return ((FileStandardInformation)info).EndOfFile;
        }
        finally { store.CloseFile(handle); }
    }, ct);

    public override Task<IReadOnlyList<StoredFile>> ListAsync(string ending, CancellationToken ct) => WithAsync<IReadOnlyList<StoredFile>>((_, store) =>
    {
        if (Open(store, File("").TrimEnd('\\'), (AccessMask)DirectoryAccessMask.FILE_LIST_DIRECTORY, CreateDisposition.FILE_OPEN, CreateOptions.FILE_DIRECTORY_FILE, optional: true) is not { } handle) return [];
        try
        {
            var status = store.QueryDirectory(out var entries, handle, "*", FileInformationClass.FileDirectoryInformation);
            if (status is not (NTStatus.STATUS_NO_MORE_FILES or NTStatus.STATUS_NO_SUCH_FILE)) Check(status, "Auflisten");
            return [.. (entries ?? []).OfType<FileDirectoryInformation>().Where(f => !f.FileAttributes.HasFlag(FileAttributes.Directory) && f.FileName.EndsWith(ending, StringComparison.Ordinal)).Take(MaxListed).Select(f => new StoredFile(f.FileName, f.EndOfFile))];
        }
        finally { store.CloseFile(handle); }
    }, ct);

    public override Task<long?> FreeAsync(CancellationToken ct) => WithAsync((_, store) =>
        store.GetFileSystemInformation(out var info, FileSystemInformationClass.FileFsFullSizeInformation) == NTStatus.STATUS_SUCCESS && info is FileFsFullSizeInformation f
            ? f.CallerAvailableAllocationUnits * f.SectorsPerAllocationUnit * f.BytesPerSector : (long?)null, ct);
}
