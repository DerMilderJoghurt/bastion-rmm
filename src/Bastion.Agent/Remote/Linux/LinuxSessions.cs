using System.Diagnostics;
using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Linux;

/// <summary>Anmeldesitzung laut systemd-logind.</summary>
public sealed record LinuxSession(string Id, uint User, string Name, string Type, string Class, bool Active, int Leader)
{
    internal static LinuxSession? Parse(string id, string properties)
    {
        var p = properties.Split('\n').Select(l => l.Split('=', 2)).Where(f => f.Length == 2).DistinctBy(f => f[0]).ToDictionary(f => f[0], f => f[1].Trim());
        return p.GetValueOrDefault("Type") is { } type && uint.TryParse(p.GetValueOrDefault("User"), out var user)
            ? new(id, user, p.GetValueOrDefault("Name") ?? "", type, p.GetValueOrDefault("Class") ?? "", p.GetValueOrDefault("Active") == "yes", int.TryParse(p.GetValueOrDefault("Leader"), out var l) ? l : 0)
            : null;
    }
}

[SupportedOSPlatform("linux")]
internal static class LinuxSessions
{
    /// <summary>Die sichtbare grafische Sitzung (x11 oder wayland) am Bildschirm des Geräts.</summary>
    public static LinuxSession? Active()
        => Run("list-sessions", "--no-legend")?.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()).OfType<string>()
            .Select(id => Run("show-session", id, "-p", "User", "-p", "Name", "-p", "Type", "-p", "Class", "-p", "Active", "-p", "Leader") is { } text ? LinuxSession.Parse(id, text) : null)
            .OfType<LinuxSession>().Where(s => s.Type is "x11" or "wayland").OrderByDescending(s => s.Active).ThenBy(s => s.Class == "greeter").FirstOrDefault();

    public static bool Lock() => Active() is { Active: true, Class: "user" } session && Run("lock-session", session.Id) is not null;

    private static string? Run(params string[] args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("loginctl", args) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? output.Result : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; } // kein systemd
    }
}
