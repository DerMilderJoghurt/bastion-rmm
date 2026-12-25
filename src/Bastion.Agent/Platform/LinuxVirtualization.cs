using Bastion.Shared.Contracts;

namespace Bastion.Agent.Platform;

/// <summary>
/// Läuft dieses Linux in einem Container oder in einer VM (ab 0.84.0)? Ein Container teilt sich den Kernel mit seinem Host und sieht dessen Hersteller, Modell und Seriennummer,
/// daran ist er also nicht zu erkennen. LXC, Docker und die anderen sagen es dem ersten Prozess selbst.
/// </summary>
internal static class LinuxVirtualization
{
    private static readonly Lazy<string?> Current = new(() => Detect(Read, path => File.Exists(path) || Directory.Exists(path)));

    public static string? Kind => Current.Value;
    public static bool IsContainer => VirtualKinds.IsContainer(Kind);

    /// <returns>Eine Art aus <see cref="VirtualKinds"/>, <see cref="VirtualKinds.None"/> = eigene Hardware, null = nicht festgestellt.</returns>
    internal static string? Detect(Func<string, string?> read, Func<string, bool> exists)
    {
        if (Container(read, exists) is { } container) return container;
        // WSL läuft in einer kleinen VM von Windows.
        if (read("/proc/sys/kernel/osrelease") is { } kernel && kernel.Contains("microsoft", StringComparison.OrdinalIgnoreCase)) return VirtualKinds.Wsl;
        string? vendor = read("/sys/class/dmi/id/sys_vendor"), model = read("/sys/class/dmi/id/product_name");
        if (VirtualKinds.OfHardware(vendor, model) is { } known) return known;
        // Dom0 von Xen steuert die Hardware, auch wenn der Prozessor einen Hypervisor meldet.
        if (read("/proc/xen/capabilities")?.Contains("control_d", StringComparison.Ordinal) == true) return VirtualKinds.None;
        if (read("/sys/hypervisor/type")?.Trim() == "xen") return VirtualKinds.Xen;
        if (read("/proc/cpuinfo") is not { } cpu) return null;
        var flags = cpu.Split('\n').FirstOrDefault(l => l.StartsWith("flags", StringComparison.Ordinal));
        if (flags is not null) return flags.Split(' ').Contains("hypervisor") ? VirtualKinds.Other : VirtualKinds.None;
        // Bei ARM nennt der Prozessor keinen Hypervisor. Mit Angaben zur Hardware ist es ein echtes Gerät.
        return string.IsNullOrWhiteSpace(vendor) && string.IsNullOrWhiteSpace(model) ? null : VirtualKinds.None;
    }

    private static string? Container(Func<string, string?> read, Func<string, bool> exists)
    {
        // systemd legt die Angabe für alle lesbar ab, sonst steht sie in der Umgebung des ersten Prozesses.
        var name = read("/run/systemd/container")?.Trim();
        if (string.IsNullOrEmpty(name))
            name = read("/proc/1/environ")?.Split('\0').FirstOrDefault(v => v.StartsWith("container=", StringComparison.Ordinal))?["container=".Length..].Trim();
        if (string.IsNullOrEmpty(name))
            return exists("/.dockerenv") ? VirtualKinds.Docker : exists("/run/.containerenv") ? VirtualKinds.Podman : exists("/proc/vz") && !exists("/proc/bc") ? VirtualKinds.OpenVz : null;
        return name.ToLowerInvariant() switch
        {
            "lxc" or "lxc-libvirt" => VirtualKinds.Lxc, "docker" => VirtualKinds.Docker, "podman" or "oci" => VirtualKinds.Podman, "openvz" => VirtualKinds.OpenVz,
            "systemd-nspawn" => VirtualKinds.Nspawn, "wsl" => VirtualKinds.Wsl, _ => VirtualKinds.Container,
        };
    }

    private static string? Read(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
