using Bastion.Agent.Remote.Linux;
using Bastion.Agent.Remote.Windows;

namespace Bastion.Agent.Interface;

/// <summary>Wer an einem Bildschirm angemeldet ist. Key ist unter Windows die Sitzung, sonst die Nummer des Benutzers.</summary>
public sealed record ScreenUser(uint Key, string Account)
{
    /// <param name="session">Windows-Sitzung, null = der Bildschirm am Gerät.</param>
    /// <returns>null, wenn dort niemand angemeldet ist.</returns>
    public static ScreenUser? At(uint? session = null)
    {
        if (OperatingSystem.IsWindows())
        {
            var id = session ?? Native.WTSGetActiveConsoleSessionId();
            return WindowsSessions.List().FirstOrDefault(s => s.Id == id && s.User.Length > 0) is { } found ? new(id, found.User) : null;
        }
        if (OperatingSystem.IsMacOS()) return MacConsole.User() is { } uid ? new(uid, NameOf(uid)) : null;
        if (!OperatingSystem.IsLinux()) return null;
        if (LinuxSessions.Active() is { } active) return active.Class == "greeter" ? null : new(active.User, active.Name);
        if (WaylandUser.Active() is { } wayland) return new(wayland.User, NameOf(wayland.User));
        // Ohne systemd, etwa bei einem Bildschirm nur über VNC: Der X-Server gehört dem, der daran arbeitet.
        return LinuxDesktop.ActiveX() is { User: >= 1000 and < 60000 } server ? new(server.User, NameOf(server.User)) : null;
    }

    private static string NameOf(uint uid)
    {
        using var id = Bastion.Agent.Actions.VerboseLog.Start(new System.Diagnostics.ProcessStartInfo("id", ["-un", uid.ToString()]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var name = id.StandardOutput.ReadToEnd().Trim();
        id.WaitForExit();
        return name.Length > 0 ? name : uid.ToString();
    }
}
