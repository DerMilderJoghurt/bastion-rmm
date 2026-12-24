using System.Management;
using System.Runtime.Versioning;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

/// <summary>
/// Texte aus der Registrierung und aus WMI ohne unsichtbare Nullzeichen (ab 0.70.0). Überall nur so lesen, ein Test achtet darauf:
/// Sonst passt „Beispiel Player\0“ nicht zu „Beispiel Player“.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class CleanReads
{
    /// <returns>null, wenn der Wert fehlt oder kein Text ist.</returns>
    public static string? Text(this RegistryKey key, string? name) => CleanText.Of(key.GetValue(name) as string);

    /// <summary>Wie gespeichert, Platzhalter wie %USERPROFILE% bleiben stehen.</summary>
    public static string? Unexpanded(this RegistryKey key, string? name) => CleanText.Of(key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);

    public static string? Text(this ManagementBaseObject found, string name) => CleanText.Of(found[name]?.ToString());
}
