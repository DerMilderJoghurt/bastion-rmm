using System.Runtime.Versioning;

namespace Bastion.Agent.Remote.Linux;

/// <summary>Ein laufender X-Server. Auth ist die Datei mit dem Zugangsschlüssel, User der Besitzer des Serverprozesses.</summary>
public sealed record XServer(string Display, string? Auth, int Vt, uint User, string Program)
{
    /// <summary>Liest Anzeige, Schlüsseldatei und Konsole aus dem Aufruf des X-Servers. GDM nennt die Anzeige dort nicht, dann ist sie leer.</summary>
    internal static XServer? Parse(string[] args, uint user)
    {
        if (args.Length == 0) return null;
        // „/usr/lib/xorg/Xorg.wrap“ und „X“ sind nur Umwege zu Xorg. Xwayland zeigt nur einzelne Fenster und taugt nicht als Bildschirm.
        var program = Path.GetFileName(args[0]);
        if (program is not ("Xorg" or "X" or "Xorg.bin" or "Xvnc" or "Xtigervnc" or "Xvfb")) return null;
        string display = "", auth = "";
        var vt = 0;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i].Length > 1 && args[i][0] == ':' && args[i].AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0) display = args[i];
            else if (args[i] == "-auth" && i + 1 < args.Length) auth = args[++i];
            else if (args[i].StartsWith("vt", StringComparison.Ordinal) && int.TryParse(args[i].AsSpan(2), out var n)) vt = n;
        }
        return new XServer(display, auth.Length > 0 ? auth : null, vt, user, program);
    }

    /// <summary>Der Server auf der sichtbaren Konsole, sonst einer ohne Konsole (VNC, xrdp), zuletzt ein unsichtbarer.</summary>
    internal static XServer? Choose(IEnumerable<XServer> servers, int activeVt)
        => servers.Where(s => s.Display.Length > 0)
            .OrderBy(s => s.Vt > 0 && s.Vt == activeVt ? 0 : s.Program == "Xvfb" ? 3 : s.Vt == 0 ? 1 : 2)
            .ThenBy(s => s.Display, StringComparer.Ordinal).FirstOrDefault();
}

/// <summary>Was auf dem Bildschirm eines Linux-Geräts gerade läuft.</summary>
[SupportedOSPlatform("linux")]
public static class LinuxDesktop
{
    public static XServer? ActiveX() => XServer.Choose(Servers(), ActiveVt());

    /// <summary>Nummer der sichtbaren Konsole, 0 = unbekannt.</summary>
    public static int ActiveVt()
    {
        try { return File.ReadAllText("/sys/class/tty/tty0/active").Trim() is { } s && s.StartsWith("tty", StringComparison.Ordinal) && int.TryParse(s.AsSpan(3), out var n) ? n : 0; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static List<XServer> Servers()
    {
        var found = new List<XServer>();
        foreach (var pid in Processes())
        {
            if (Args(pid) is not { Length: > 0 } args || XServer.Parse(args, Owner(pid)) is not { } server) continue;
            found.Add(server.Display.Length > 0 ? server : server with { Display = DisplayOf(server.Auth) ?? "" });
        }
        return found;
    }

    /// <summary>GDM verrät die Anzeige nur den Programmen der Sitzung: eines mit derselben Schlüsseldatei suchen.</summary>
    private static string? DisplayOf(string? auth)
    {
        if (auth is null) return null;
        foreach (var pid in Processes())
            if (Environment(pid) is { } env && env.GetValueOrDefault("XAUTHORITY") == auth && env.GetValueOrDefault("DISPLAY") is { Length: > 0 } display)
                return display;
        return null;
    }

    internal static IEnumerable<int> Processes()
        => Directory.EnumerateDirectories("/proc").Select(d => int.TryParse(Path.GetFileName(d), out var pid) ? pid : 0).Where(pid => pid > 0);

    private static string[]? Args(int pid) => Read($"/proc/{pid}/cmdline");

    internal static Dictionary<string, string>? Environment(int pid)
        => Read($"/proc/{pid}/environ")?.Select(l => l.Split('=', 2)).Where(p => p.Length == 2).DistinctBy(p => p[0]).ToDictionary(p => p[0], p => p[1]);

    private static string[]? Read(string file)
    {
        // Prozesse können jederzeit enden.
        try { return File.ReadAllText(file).Split('\0', StringSplitOptions.RemoveEmptyEntries); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static uint Owner(int pid)
    {
        try
        {
            var line = File.ReadLines($"/proc/{pid}/status").FirstOrDefault(l => l.StartsWith("Uid:", StringComparison.Ordinal));
            return line is not null && uint.TryParse(line.Split('\t', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(2), out var uid) ? uid : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }
}
