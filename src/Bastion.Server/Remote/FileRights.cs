using Bastion.Server.Users;
using Bastion.Shared.Contracts;

namespace Bastion.Server.Remote;

/// <summary>Welches Recht eine Anfrage im Dateibrowser braucht (ab 0.107.0). Geprüft wird im Relay, der Browser blendet nur aus.</summary>
public static class FileRights
{
    public static readonly IReadOnlyList<string> All =
        [Permissions.FilesView, Permissions.FilesViewDownload, Permissions.FilesViewSpace, Permissions.FilesEditUpload, Permissions.FilesEditFolders, Permissions.FilesEditDelete];

    /// <summary>null = diese Anfrage gibt es nicht.</summary>
    public static string? For(string? op) => op switch
    {
        RemoteFilesProtocol.OpRoots or RemoteFilesProtocol.OpList or RemoteFilesProtocol.OpHome or RemoteFilesProtocol.OpProperties or RemoteFilesProtocol.OpSize or RemoteFilesProtocol.OpSearch => Permissions.FilesView,
        RemoteFilesProtocol.OpDownload or RemoteFilesProtocol.OpDownloadZip => Permissions.FilesViewDownload,
        RemoteFilesProtocol.OpUsage or RemoteFilesProtocol.OpCleanup => Permissions.FilesViewSpace,
        // Ordner legt OpMkdirs nur an, wenn jemand einen ganzen Ordner hochlädt.
        RemoteFilesProtocol.OpUpload or RemoteFilesProtocol.OpUploadCheck or RemoteFilesProtocol.OpMkdirs => Permissions.FilesEditUpload,
        RemoteFilesProtocol.OpMkdir or RemoteFilesProtocol.OpRename or RemoteFilesProtocol.OpCopy or RemoteFilesProtocol.OpMove or RemoteFilesProtocol.OpZip or RemoteFilesProtocol.OpAttributes => Permissions.FilesEditFolders,
        RemoteFilesProtocol.OpDelete or RemoteFilesProtocol.OpCleanupRun => Permissions.FilesEditDelete,
        _ => null,
    };

    /// <summary>Was der Benutzer bei diesem Kunden mit Dateien darf.</summary>
    public static IReadOnlySet<string> Of(EffectiveAccess access, Guid? customer) => All.Where(r => access.Has(r, customer)).ToHashSet();

    /// <summary>Darf er nichts am Gerät ändern?</summary>
    public static bool ReadOnly(IReadOnlySet<string> rights) => !rights.Contains(Permissions.FilesEditUpload) && !rights.Contains(Permissions.FilesEditFolders) && !rights.Contains(Permissions.FilesEditDelete);
}
