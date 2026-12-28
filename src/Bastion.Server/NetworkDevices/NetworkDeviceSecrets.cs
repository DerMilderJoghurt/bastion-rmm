using System.Security.Cryptography;
using System.Text.Json;
using Bastion.Server.Data;
using Bastion.Shared.Contracts;
using Microsoft.AspNetCore.DataProtection;

namespace Bastion.Server.NetworkDevices;

/// <summary>Geheime Angaben eines Netzwerkgeräts. Leer = nicht gesetzt.</summary>
public sealed record DeviceSecrets(string? Community = null, string? AuthPassword = null, string? PrivacyPassword = null, string? Tr064Password = null,
    string? SshPassword = null, string? SshKey = null, string? SshPassphrase = null, string? RestPassword = null, string? VmwarePassword = null);

/// <summary>Ver- und entschlüsselt die Zugangsdaten. Sie verlassen den Server nur in Richtung des Agents, der sie für die Abfrage braucht, nie zum Browser.</summary>
public sealed class NetworkDeviceSecrets(IDataProtectionProvider dataProtection)
{
    private IDataProtector For(Guid device) => dataProtection.CreateProtector("Bastion.NetworkDevice.Secrets.v1", device.ToString("N"));

    public DeviceSecrets Read(NetworkDeviceEntity device)
    {
        if (string.IsNullOrEmpty(device.Secrets)) return new();
        try { return JsonSerializer.Deserialize<DeviceSecrets>(For(device.Id).Unprotect(device.Secrets)) ?? new(); }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return new(); }
    }

    public void Write(NetworkDeviceEntity device, DeviceSecrets secrets)
        => device.Secrets = secrets == new DeviceSecrets() ? null : For(device.Id).Protect(JsonSerializer.Serialize(secrets));

    public NetDeviceTarget Target(NetworkDeviceEntity device, bool full) => Target(device, Read(device), full);

    public static NetDeviceTarget Target(NetworkDeviceEntity d, DeviceSecrets secrets, bool full)
        => new(d.Id, d.Host, d.Ping, d.Snmp ? Access(d, secrets) : null, d.Tr064 ? new(d.Tr064User, secrets.Tr064Password) : null, full);

    /// <summary>Zugang per SSH, null = ausgeschaltet.</summary>
    public SshAccess? Ssh(NetworkDeviceEntity device) => Ssh(device, Read(device));

    public static SshAccess? Ssh(NetworkDeviceEntity d, DeviceSecrets s) => d.Ssh ? new(d.SshPort, d.SshUser, s.SshPassword, s.SshKey, s.SshPassphrase, d.SshHostKey, d.SshOldMethods) : null;

    /// <summary>Zugang über REST, null = ausgeschaltet.</summary>
    public RestAccess? Rest(NetworkDeviceEntity device) => Rest(device, Read(device));

    public static RestAccess? Rest(NetworkDeviceEntity d, DeviceSecrets s) => d.Rest ? new(d.RestTls, d.RestPort, d.RestUser, s.RestPassword, d.RestCertificate) : null;

    /// <summary>Zugang zu ESXi oder vCenter, null = ausgeschaltet.</summary>
    public RestAccess? Vmware(NetworkDeviceEntity device) => Vmware(device, Read(device));

    public static RestAccess? Vmware(NetworkDeviceEntity d, DeviceSecrets s) => d.Vmware ? new(true, d.VmwarePort, d.VmwareUser, s.VmwarePassword, d.VmwareCertificate) : null;

    private static SnmpAccess Access(NetworkDeviceEntity d, DeviceSecrets s) => d.SnmpVersion == SnmpOptions.V3
        ? new(d.SnmpVersion, d.SnmpPort, null, d.SnmpUser, d.SnmpLevel, d.SnmpAuth, s.AuthPassword, d.SnmpPrivacy, s.PrivacyPassword)
        : new(d.SnmpVersion, d.SnmpPort, s.Community);
}
