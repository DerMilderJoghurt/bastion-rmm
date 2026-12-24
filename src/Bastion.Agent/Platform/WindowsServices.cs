using System.Runtime.Versioning;
using Bastion.Agent.Actions;
using Microsoft.Win32;

namespace Bastion.Agent.Platform;

internal static class WindowsServices
{
    /// <summary>
    /// Ist ein Dienst eingerichtet? Der Schlüssel allein reicht nicht: Windows legt für manche Dienste auch dort einen an, wo es sie nicht gibt,
    /// etwa „NTDS“ mit den Leistungsindikatoren auf normalen PCs. Ein echter Dienst hat Programm und Startart.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static bool Installed(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
        return key?.GetValue("Start") is int && key.Text("ImagePath") is { Length: > 0 };
    }
}
