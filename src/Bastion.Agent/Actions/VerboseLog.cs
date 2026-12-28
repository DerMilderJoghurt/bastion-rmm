using System.Diagnostics;
using System.Globalization;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// „Ausführliches Log“ (ab 0.74.0): schreibt für die Fehlersuche auch Einzelschritte mit, die sonst zu viel wären, z. B. jedes gestartete Hilfsprogramm. Schaltet
/// sich nach <see cref="Duration"/> selbst ab und übersteht einen Neustart. Kennwörter, Tokens, Skripte und Nachrichten stehen auch dann nie im Log.
/// </summary>
internal static class VerboseLog
{
    public static readonly TimeSpan Duration = TimeSpan.FromHours(24);
    private static string? _file;
    private static LogBuffer? _log;
    private static long _until;

    public static bool On => DateTime.UtcNow.Ticks < Volatile.Read(ref _until);
    public static DateTimeOffset? Until => On ? new DateTimeOffset(Volatile.Read(ref _until), TimeSpan.Zero) : null;

    public static void Use(string dataDirectory, LogBuffer log)
    {
        (_file, _log) = (Path.Combine(dataDirectory, "log-verbose"), log);
        try
        {
            if (File.Exists(_file) && DateTimeOffset.TryParse(File.ReadAllText(_file), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var until) && until <= DateTimeOffset.UtcNow + Duration) Volatile.Write(ref _until, until.UtcTicks);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void Set(bool on)
    {
        var until = on ? DateTimeOffset.UtcNow + Duration : default;
        Volatile.Write(ref _until, on ? until.UtcTicks : 0);
        if (_file is null) return;
        // Lässt es sich nicht merken, gilt es bis zum nächsten Neustart.
        try { if (on) File.WriteAllText(_file, until.ToString("O", CultureInfo.InvariantCulture)); else File.Delete(_file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void Step(string source, string text) { if (On) _log?.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} TRACE {source}: {text}"); }

    /// <summary>Steht immer im Log, auch ohne „Ausführliches Log“ (ab 0.108.0).</summary>
    public static void Warn(string source, string text) => _log?.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} WARN  {source}: {text}");

    /// <summary>
    /// Startet ein Hilfsprogramm und hält es im ausführlichen Log fest. Genannt werden nur der Name und ein erster Schalter wie „-W“: In den übrigen Angaben kann ein
    /// Kennwort stehen.
    /// </summary>
    public static Process? Start(ProcessStartInfo info)
    {
        if (!On) return Process.Start(info);
        var first = info.ArgumentList.Count > 0 ? info.ArgumentList[0] : info.Arguments.Split(' ')[0];
        var text = $"starte {Path.GetFileName(info.FileName)}{(first.Length is > 1 and < 24 && (first[0] is '-' or '/' || first.All(char.IsAsciiLetterLower)) && !first.Contains('=') ? " " + first : "")}";
        try
        {
            var process = Process.Start(info);
            Step("Programm", $"{text} (Prozess {process?.Id})");
            return process;
        }
        catch (Exception ex) { Step("Programm", $"{text}: {(ex is System.ComponentModel.Win32Exception { NativeErrorCode: 2 } ? "gibt es auf diesem Gerät nicht" : ex.Message)}"); throw; }
    }
}

/// <summary>Beschreibt Aufträge für das Log (ab 0.74.0). Aufgeführt wird nur, was hier steht. Alles andere kann vertraulich sein und fehlt.</summary>
internal static class ActionLog
{
    private static readonly HashSet<string> Shown = new(StringComparer.Ordinal)
    {
        "op", "name", "id", "pid", "tree", "path", "type", "drive", "manager", "source", "version", "log", "levels", "lines", "level", "delay", "timeout", "timezone", "macs", "node", "container", "tail",
        "profile", "on", "dir", "action", "protocol", "port", "program", "account", "existing", "files", "admin", "enabled", "restarts", "full", "test", "clear", "checkpoint", "target", "eventId", "max", "fullname", "mustchange", "hide", "demand", "offline", "open", "area", "service",
    };

    /// <summary>Fragt eine offene Seite oder der Server ständig ab: nur im ausführlichen Log.</summary>
    public static bool IsPolling(AgentActionRequest r)
        => r.Kind is AgentActions.BitLockerStatus or AgentActions.NetDevice or AgentActions.Ssh or AgentActions.Rest or AgentActions.Flow or AgentActions.SnmpTraps or AgentActions.NetPorts or AgentActions.Processes or AgentActions.Updates or AgentActions.Log or AgentActions.ChatPeople || r.Kind == AgentActions.LogVerbose && !r.Args.ContainsKey("on") || r.Args.GetValueOrDefault("op") == "state";

    public static string Describe(AgentActionRequest r)
    {
        var parts = new List<string>();
        foreach (var (key, value) in r.Args)
        {
            if (string.IsNullOrEmpty(value)) continue;
            if (Shown.Contains(key) && !(r.Kind == AgentActions.AdminAccount && key == "id")) parts.Add($"{key} {Short(value)}");
            else if (key == "why") parts.Add(Short(value, 200));
            else if (key == "ids" && r.Kind == AgentActions.RoleAction) { if (ServiceRules.TryRead(value, null, out var rows, out _) && rows.Count > 0) parts.Add(rows.Count == 1 ? Short(rows[0]) : $"{rows.Count} Einträge: {Short(string.Join(", ", rows), 200)}"); }
            else if (key == "ids") parts.Add($"{value.Split(',').Length} Einträge");
            else if (key == "items" && r.Kind == AgentActions.VulnScan) parts.Add($"{value.Split("\"key\"").Length - 1} Programme");
        }
        return parts.Count == 0 ? r.Kind : $"{r.Kind} ({string.Join(", ", parts)})";
    }

    /// <summary>Die Antwort ohne Werte, die nicht ins Log gehören: Manche Programme wiederholen ihre Eingabe in der Fehlermeldung.</summary>
    public static string Result(AgentActionRequest r, AgentActionResult result)
    {
        var state = result.Ok ? "ok" : "fehlgeschlagen";
        if (r.Kind is AgentActions.PackageTest or AgentActions.ConnectOpen or AgentActions.ConnectUnlink || string.IsNullOrWhiteSpace(result.Message)) return state;
        var text = result.Message;
        foreach (var (key, value) in r.Args)
            if (!Shown.Contains(key) && value is { Length: > 2 }) text = text.Replace(value, "•••", StringComparison.Ordinal);
        return $"{state}, {Short(text, 400).TrimEnd('.')}";
    }

    private static string Short(string text, int max = 100)
    {
        var line = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        return line.Length > max ? line[..max] + " …" : line;
    }
}
