using System.Buffers.Binary;
using Microsoft.Extensions.Options;

namespace Bastion.Server.Remote;

/// <summary>
/// Das Programm „Bastion Connect“ für den PC des Technikers (Ordner connect/ im Image, gebaut aus src/Bastion.Connect).
/// Beim Herunterladen hängt der Server seine Adresse an, damit nichts einzugeben ist.
/// </summary>
public sealed class ConnectSetup(IOptions<BastionOptions> options, IWebHostEnvironment env, Updates.UpdateSigningKey? key = null)
{
    public const string FileName = "bastion-connect.exe";
    internal static readonly byte[] Magic = "BASTION-CONNECT1"u8.ToArray();

    private string Directory => string.IsNullOrEmpty(options.Value.ConnectPath) ? Path.Combine(env.ContentRootPath, "connect") : options.Value.ConnectPath;

    /// <summary>Womit sich die Pakete für Linux und macOS bauen lassen.</summary>
    public bool AvailableFor(string system, string arch) => system switch
    {
        "windows" => Available,
        "linux" => Version is not null && File.Exists(Path.Combine(Directory, $"linux-{arch}", "bastion-connect")),
        "macos" => Version is not null && File.Exists(Path.Combine(Directory, $"darwin-{arch}", "bastion-connect")),
        _ => false,
    };

    public byte[] Deb(string arch, string serverUrl, string? thumbprint, string? claim = null) => ConnectPackages.Deb(Directory, Version!, arch, ConnectPackages.ServerJson(serverUrl, thumbprint, claim, key?.PublicKeyBase64));
    public byte[] MacApp(string arch, string serverUrl, string? thumbprint, string? claim = null) => ConnectPackages.MacApp(Directory, Version!, arch, ConnectPackages.ServerJson(serverUrl, thumbprint, claim, key?.PublicKeyBase64));
    /// <summary>Installationsskript für Linux und macOS.</summary>
    public string Script(string system, string baseUrl, string curlOptions) => ConnectPackages.Script(Directory, system, baseUrl, curlOptions);
    public string WindowsScript(string setupUrl, string curlOptions, byte[] setup) => ConnectPackages.WindowsScript(Directory, Version ?? "", setupUrl, curlOptions, setup);

    public bool Available => File.Exists(Path.Combine(Directory, FileName));

    /// <summary>Version des Programms, unabhängig von Server und Agent.</summary>
    public string? Version
    {
        get
        {
            try { return File.ReadAllText(Path.Combine(Directory, "VERSION")).Trim(); }
            catch (IOException) { return null; }
        }
    }

    /// <summary>Neuere Version für das installierte Programm, sonst null. Um das Zusatzprogramm des Agents kümmert sich der Agent.</summary>
    public string? UpdateFor(ConnectSession session)
        => session is { OnAgent: null, ClientVersion: { } installed } && Available && System.Version.TryParse(Version, out var own) && own > installed ? Version : null;

    /// <summary>Kennt dieser Server keine neuere Version? null, solange sich noch nichts gemeldet hat oder das Setup fehlt.</summary>
    public bool? IsCurrent(ConnectSession session)
        => session.ClientVersion is { } installed && Available && System.Version.TryParse(Version, out var own) ? own <= installed : null;

    public async Task<byte[]> BuildAsync(string serverUrl, string? thumbprint, CancellationToken ct, string? claim = null)
        => Append(await File.ReadAllBytesAsync(Path.Combine(Directory, FileName), ct), serverUrl, thumbprint, claim, key?.PublicKeyBase64);

    /// <summary>Aufbau am Dateiende: JSON, u32 Länge (Little Endian), Kennung. Windows ignoriert Daten hinter dem Programm.</summary>
    internal static byte[] Append(byte[] exe, string serverUrl, string? thumbprint, string? claim = null, string? sign = null)
    {
        var json = ConnectPackages.ServerJson(serverUrl, thumbprint, claim, sign);
        var result = new byte[exe.Length + json.Length + 4 + Magic.Length];
        exe.CopyTo(result, 0);
        json.CopyTo(result, exe.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(exe.Length + json.Length), (uint)json.Length);
        Magic.CopyTo(result, result.Length - Magic.Length);
        return result;
    }
}
