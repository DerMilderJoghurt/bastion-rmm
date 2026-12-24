using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Bastion.Agent.Platform;
using Bastion.Agent.Remote.Windows;
using Bastion.Shared.Contracts;
using Microsoft.Win32.SafeHandles;

namespace Bastion.Agent.Channels;

/// <summary>
/// Dateibrowser mit den Rechten eines angemeldeten Benutzers (Windows, ab 0.79.0). Er sieht damit dieselben Netzlaufwerke wie der Benutzer und kommt
/// nirgends hin, wo der Benutzer selbst nicht hinkommt. Meldet er sich ab, endet die Verbindung.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class UserFiles : IDisposable
{
    private readonly SafeAccessTokenHandle _token;
    private readonly uint _session;
    public string Account { get; }
    public string Sid { get; }

    private UserFiles(uint session, string account, SafeAccessTokenHandle token)
    {
        (_session, Account, _token) = (session, account, token);
        using var identity = new WindowsIdentity(token.DangerousGetHandle());
        Sid = identity.User?.Value ?? "";
    }

    /// <summary>Die Sitzung, in der das Konto angemeldet ist: die aktive zuerst, sonst eine getrennte.</summary>
    public static UserFiles Open(string account)
    {
        var session = WindowsSessions.List().Where(s => s.User.Length > 0 && s.User.Equals(account, StringComparison.OrdinalIgnoreCase)).OrderByDescending(s => s.State == "Aktiv").ThenByDescending(s => s.Console).FirstOrDefault()
            ?? throw new InvalidOperationException($"{account} ist nicht mehr angemeldet.");
        if (!WTSQueryUserToken(session.Id, out var token)) throw new InvalidOperationException($"Windows gibt die Rechte von {account} nicht frei.");
        return new UserFiles(session.Id, session.User, new SafeAccessTokenHandle(token));
    }

    /// <summary>Alles, was darin startet, läuft als der Benutzer, auch in anderen Threads.</summary>
    public async Task RunAsync(Func<CancellationToken, Task> work, CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        // Eine Nummer vergibt Windows nach dem Abmelden neu, deshalb zählt auch der Name.
        using var watch = new Timer(_ => { if (!WindowsSessions.List().Any(s => s.Id == _session && s.User.Equals(Account, StringComparison.OrdinalIgnoreCase))) stop.Cancel(); }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        await WindowsIdentity.RunImpersonatedAsync(_token, () => work(stop.Token));
    }

    /// <summary>Kurz wieder als Dienst, zum Beispiel fürs Log: Der Benutzer darf dort nicht schreiben.</summary>
    public static void AsService(Action action) => WindowsIdentity.RunImpersonated(SafeAccessTokenHandle.InvalidHandle, action);

    public (string Path, string User) Desktop() => WindowsDesktopFolder.Desktop(_session) is { } d ? d : (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\", Account);

    /// <summary>Netzlaufwerke des Benutzers. Ein Server, der nicht antwortet, hält Windows sonst bis zu einer halben Minute auf.</summary>
    public List<DriveDto> Network()
    {
        var known = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            Bastion.Agent.Actions.UserHives.Use(Sid, "Network", false, key =>
            {
                foreach (var letter in key?.GetSubKeyNames() ?? []) { using var drive = key!.OpenSubKey(letter); known[letter.ToUpperInvariant() + @":\"] = drive?.Text("RemotePath"); }
                return true;
            });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.Security.SecurityException) { }
        // Ohne „Verbindung bei Anmeldung wiederherstellen“ steht ein Laufwerk nicht in der Registrierung.
        for (var c = 'A'; c <= 'Z'; c++) if (GetDriveTypeW($@"{c}:\") == 4) known.TryAdd($@"{c}:\", null);
        var asked = known.Select(k => (k.Key, k.Value, Task: Task.Run(() => Measure(k.Key)))).ToList();
        Task.WaitAll([.. asked.Select(a => (Task)a.Task)], TimeSpan.FromSeconds(6));
        return [.. asked.OrderBy(a => a.Key, StringComparer.OrdinalIgnoreCase).Select(a => a.Task is { IsCompletedSuccessfully: true, Result: { } m }
            ? new DriveDto(a.Key, a.Value ?? Remote(a.Key), m.Format, m.Total, m.Free, false, Kind: "network")
            : new DriveDto(a.Key, a.Value ?? Remote(a.Key), null, 0, 0, false, Kind: "unreachable"))];
    }

    private static (string Format, long Total, long Free)? Measure(string root)
    {
        try { var d = new DriveInfo(root); return d.IsReady ? (d.DriveFormat, d.TotalSize, d.AvailableFreeSpace) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? Remote(string root)
    {
        var buffer = new char[1024];
        var size = buffer.Length;
        return WNetGetConnectionW(root[..2], buffer, ref size) == 0 ? new string(buffer).Split('\0')[0] : null;
    }

    public void Dispose() => _token.Dispose();

    [DllImport("wtsapi32.dll", SetLastError = true)] private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint GetDriveTypeW(string root);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int WNetGetConnectionW(string local, [Out] char[] remote, ref int length);
}

/// <summary>Schreibt auch dann als Dienst ins Log, wenn der Kanal gerade als Benutzer läuft.</summary>
internal sealed class ServiceLogger<T>(ILogger<T> inner) : ILogger<T>
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => inner.BeginScope(state);
    public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (OperatingSystem.IsWindows()) UserFiles.AsService(() => inner.Log(logLevel, eventId, state, exception, formatter));
        else inner.Log(logLevel, eventId, state, exception, formatter);
    }
}
