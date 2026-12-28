using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Channels;
using Bastion.Agent.Remote.Windows;

namespace Bastion.Agent.Interface;

/// <summary>
/// Meldet einen Benutzer so ab, dass seine Programme nach dem Speichern fragen und ablehnen dürfen (ab 0.103.2). „shutdown /l“, „logoff“ und WTSLogoffSession fragen die Programme zwar, beenden die Sitzung aber auch
/// gegen ihren Willen. Sitzt jemand am Bildschirm, startet der Dienst deshalb diese Programmdatei mit <see cref="Command"/> in der Sitzung, und Windows fragt selbst (ExitWindowsEx). In einer gesperrten oder getrennten
/// Sitzung nimmt Windows diesen Aufruf an und tut dann nichts. Dort fragt der Agent die Programme selbst (<see cref="AskCommand"/>, ab 0.103.3) und meldet erst ab, wenn keins ablehnt.
/// </summary>
public static class SignOut
{
    public const string Command = "sign-out", AskCommand = "sign-out-ask";
    /// <summary>Lehnt Windows den Aufruf ab, endet das Programm mit dieser Zahl plus Fehlernummer. Alle anderen Codes können vom Abmelden selbst kommen, das reißt auch dieses Programm mit.</summary>
    internal const int Refused = 20_000;
    private const uint Logoff = 0, Planned = 0x80000000;

    /// <summary>Wie es ausging. Ob die Sitzung wirklich weg ist, zeigt nur die Liste der Sitzungen.</summary>
    /// <param name="Text">Fürs Log.</param>
    /// <param name="Program">Dieses Programm lehnt ab oder wartet auf eine Antwort, die Sitzung bleibt. Leer = Name unbekannt, null = niemand lehnt ab.</param>
    /// <param name="Reason">Warum, falls das Programm es Windows gesagt hat.</param>
    /// <param name="Opened">Prozess, der auf die Frage nicht geantwortet hat. Meist steht dort jetzt ein Fenster „Speichern?“ offen.</param>
    public sealed record Answer(string Text, string? Program = null, string? Reason = null, uint? Opened = null);

    // ---- läuft in der Sitzung, mit den Rechten des Benutzers ----
    public static int Run()
    {
        if (!OperatingSystem.IsWindows()) return 1;
        // Ohne EWX_FORCE und EWX_FORCEIFHUNG, sonst wäre die Arbeit doch weg.
        return ExitWindowsEx(Logoff, Planned) ? 0 : Refused + Marshal.GetLastPInvokeError();
    }

    // ---- läuft in der Sitzung als SYSTEM, sonst sind Programme mit höheren Rechten nicht zu erreichen ----
    /// <param name="file">Dorthin kommt die Antwort.</param>
    /// <param name="spared">Fehlt bei der ersten Frage, danach die Prozesse, die in Ruhe bleiben: „0,4711“.</param>
    public static int RunAsk(string? file, string? spared)
    {
        if (!OperatingSystem.IsWindows() || file is null) return 1;
        File.WriteAllText(file, JsonSerializer.Serialize(SessionWindows.Ask(spared?.Split(',').Select(p => uint.TryParse(p, out var id) ? id : 0).ToHashSet())));
        return 0;
    }

    // ---- Dienst ----
    /// <param name="spared">null = die erste Frage. Danach fragt immer der Agent selbst und lässt diese Prozesse in Ruhe.</param>
    [SupportedOSPlatform("windows")]
    public static async Task<Answer> AskAsync(NoticeScreen screen, IReadOnlyCollection<uint>? spared)
    {
        var tool = Environment.ProcessPath ?? throw new InvalidOperationException("Der Agent kennt seinen eigenen Programmpfad nicht.");
        if (screen.State == "active" && spared is null)
        {
            var code = await new WindowsUserSession(screen.Key) { Hidden = true }.RunAsync(tool, [Command], TimeSpan.FromSeconds(30));
            return Problem(code) is { } problem ? throw new InvalidOperationException(problem) : new($"Windows fragt die Programme, Code {code}");
        }
        var file = Path.Combine(AgentPaths.DefaultDataDirectory(), $"sign-out-{Guid.NewGuid():N}.json");
        try
        {
            var code = await WindowsSessionLauncher.RunAsync(screen.Key, spared is null ? [AskCommand, file] : [AskCommand, file, string.Join(',', spared.Prepend(0u))], TimeSpan.FromMinutes(2));
            if (code != 0 || !File.Exists(file) || JsonSerializer.Deserialize<Answer>(await File.ReadAllTextAsync(file)) is not { } answer)
                throw new InvalidOperationException(code is null ? "Die Programme in der Sitzung haben nicht rechtzeitig geantwortet" : $"Die Programme in der Sitzung ließen sich nicht fragen, Code {code}");
            if (answer.Program is null && !Native.WTSLogoffSession(IntPtr.Zero, screen.Key, false)) throw new Win32Exception();
            return answer;
        }
        catch (JsonException ex) { throw new InvalidOperationException("Die Antwort aus der Sitzung ist nicht lesbar", ex); }
        finally { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <returns>null = Windows hat den Aufruf angenommen.</returns>
    internal static string? Problem(int? code) => code is >= Refused and < Refused + 16_000 ? $"Windows meldet Fehler {code - Refused}, {new Win32Exception(code.Value - Refused).Message.TrimEnd('.', ' ')}" : null;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool ExitWindowsEx(uint flags, uint reason);
}
