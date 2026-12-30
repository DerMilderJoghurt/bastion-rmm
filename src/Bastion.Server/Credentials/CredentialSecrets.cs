using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Server.Credentials;

/// <summary>Geheime Angaben eines Zugangs. Leer = nicht gesetzt.</summary>
public sealed record AccessSecrets(string? Password = null, string? Key = null, string? Passphrase = null)
{
    public override string ToString() => "***";
}

/// <summary>Ver- und entschlüsselt die Zugänge. An den Browser gehen Kennwort und Schlüssel nie, an Bastion Connect nur im Augenblick des Verbindens.</summary>
public sealed class CredentialSecrets(IDataProtectionProvider dataProtection)
{
    private IDataProtector For(Guid id) => dataProtection.CreateProtector("Bastion.Credential.Secrets.v1", id.ToString("N"));

    /// <returns>null = steht da, lässt sich aber nicht mehr entschlüsseln.</returns>
    public AccessSecrets? Read(CredentialEntity c)
    {
        if (string.IsNullOrEmpty(c.Secrets)) return new();
        try { return JsonSerializer.Deserialize<AccessSecrets>(For(c.Id).Unprotect(c.Secrets)) ?? new(); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return null; }
    }

    public void Write(CredentialEntity c, AccessSecrets s)
    {
        c.Secrets = s.Password is null && s.Key is null ? null : For(c.Id).Protect(JsonSerializer.Serialize(s));
        (c.HasPassword, c.HasKey) = (s.Password is not null, s.Key is not null);
    }
}
