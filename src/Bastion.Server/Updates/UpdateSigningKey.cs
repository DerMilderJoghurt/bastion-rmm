using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Bastion.Shared.Crypto;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Bastion.Server.Updates;

/// <summary>
/// Ed25519-Schlüssel, mit dem der Server Agent-Updates signiert. Wird beim ersten Start erzeugt und
/// verschlüsselt in der Datenbank abgelegt. Agents merken sich den öffentlichen Teil beim ersten Verbinden
/// und nehmen danach nur noch Updates an, die mit genau diesem Schlüssel signiert sind.
/// </summary>
public sealed class UpdateSigningKey
{
    private const string KeyName = "agent-update-ed25519";
    private const string Purpose = "Bastion.UpdateSigningKey.v1";

    private byte[]? _privateKey;

    public string PublicKeyBase64 { get; private set; } = "";

    public bool IsLoaded => _privateKey is not null;

    /// <summary>Lädt den Schlüssel oder legt ihn an. Läuft einmal beim Start, nach der Migration.</summary>
    public async Task InitializeAsync(IServiceProvider services, ILogger logger, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BastionDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose);

        var row = await db.ServerKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Name == KeyName, ct);
        if (row is null)
        {
            var created = Ed25519.NewPrivateKey();
            db.ServerKeys.Add(new ServerKeyEntity
            {
                Name = KeyName,
                ProtectedValue = Convert.ToBase64String(protector.Protect(created)),
                CreatedUtc = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(ct);
            _privateKey = created;
            logger.LogInformation("Neuer Schlüssel für Agent-Updates erzeugt");
        }
        else
        {
            _privateKey = protector.Unprotect(Convert.FromBase64String(row.ProtectedValue));
        }
        PublicKeyBase64 = Convert.ToBase64String(Ed25519.PublicKeyOf(_privateKey));
        logger.LogInformation("Öffentlicher Update-Schlüssel: {Key}", PublicKeyBase64);
    }

    public string Sign(string runtimeIdentifier, string version, string sha256)
    {
        var key = _privateKey ?? throw new InvalidOperationException("Update-Schlüssel ist nicht geladen.");
        return Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.Payload(runtimeIdentifier, version, sha256)));
    }

    public string SignSensor(string id, string version, string sha256)
    {
        var key = _privateKey ?? throw new InvalidOperationException("Update-Schlüssel ist nicht geladen.");
        return Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.SensorPayload(id, version, sha256)));
    }

    public string SignSensorPrograms(string id, string version, IReadOnlyDictionary<string, SensorProgramDto> programs)
    {
        var key = _privateKey ?? throw new InvalidOperationException("Update-Schlüssel ist nicht geladen.");
        return Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.SensorProgramsPayload(id, version, programs)));
    }

    /// <param name="order">Auftrag für ein eigenes Paket als JSON.</param>
    public string SignOwnPackage(string order)
    {
        var key = _privateKey ?? throw new InvalidOperationException("Update-Schlüssel ist nicht geladen.");
        return Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.OwnPackagePayload(order)));
    }

    /// <summary>Nachweis für ein neues Zertifikat, siehe <see cref="ServerCertificateProof"/>.</summary>
    public string SignCertificate(string nonce, string thumbprint)
    {
        var key = _privateKey ?? throw new InvalidOperationException("Update-Schlüssel ist nicht geladen.");
        return Convert.ToBase64String(Ed25519.Sign(key, ServerCertificateProof.Payload(nonce, thumbprint)));
    }

    public string SignTool(string name, string runtimeIdentifier, string version, string sha256)
    {
        var key = _privateKey ?? throw new InvalidOperationException("Update-Schlüssel ist nicht geladen.");
        return Convert.ToBase64String(Ed25519.Sign(key, UpdateSignature.ToolPayload(name, runtimeIdentifier, version, sha256)));
    }
}
