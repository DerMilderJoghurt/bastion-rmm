using System.ComponentModel;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions.Autostart;

/// <summary>Ein Eintrag mit dem, was sich damit machen lässt. Ohne Aktion lässt er sich nur ansehen.</summary>
/// <param name="Toggle">Ein- oder ausschalten.</param>
/// <param name="Run">Jetzt starten, ohne auf das Ende zu warten.</param>
internal sealed record AutostartItem(AutostartEntryDto Entry, Func<bool, Task>? Toggle = null, Func<Task>? Run = null)
{
    public AutostartEntryDto ToDto() => Entry with { CanToggle = Toggle is not null, CanRun = Run is not null };
}

/// <summary>Autostart und geplante Aufgaben ansehen, ein- und ausschalten und von Hand starten (ab 0.71.0).</summary>
public static class AutostartActions
{
    private static readonly SemaphoreSlim One = new(1, 1);

    private static async Task<(List<AutostartItem> Items, List<string> Notes)> ReadAsync()
    {
        var notes = new List<string>();
        var items = OperatingSystem.IsWindows() ? await WindowsAutostart.ReadAsync(notes)
            : OperatingSystem.IsLinux() ? await LinuxAutostart.ReadAsync(notes)
            : OperatingSystem.IsMacOS() ? MacAutostart.Read(notes) : [];
        return (items, notes);
    }

    public static async Task<AgentActionResult> ListAsync() => Result(await ReadAsync(), "");

    private static AgentActionResult Result((List<AutostartItem> Items, List<string> Notes) read, string message)
    {
        // Fehlt etwas wegen der Menge, dann zuerst, was zum Betriebssystem gehört.
        var all = read.Items.Select(i => i.ToDto()).OrderBy(i => i.System).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var state = new AutostartDto(all.Take(AutostartDto.MaxItems).ToList(), read.Notes.Count > 0 ? read.Notes : null, Math.Max(0, all.Count - AutostartDto.MaxItems));
        return new(true, message.Length > 0 ? message : $"{all.Count} Einträge", state.Pack());
    }

    public static async Task<AgentActionResult> RunAsync(IReadOnlyDictionary<string, string> args)
    {
        if (!await One.WaitAsync(TimeSpan.FromSeconds(1))) return new(false, "Am Autostart läuft gerade schon eine Änderung.");
        try
        {
            var item = (await ReadAsync()).Items.FirstOrDefault(i => i.Entry.Id == args.GetValueOrDefault("id"));
            if (item is null) return new(false, "Diesen Eintrag gibt es am Gerät nicht mehr. Bitte neu abfragen.");
            var name = item.Entry.Name;
            switch (args.GetValueOrDefault("op"))
            {
                case "toggle":
                    if (item.Toggle is not { } toggle) return new(false, item.Entry.Note ?? "Dieser Eintrag lässt sich hier nicht ein- oder ausschalten.");
                    var on = args.GetValueOrDefault("on") == "1";
                    await toggle(on);
                    var after = await ReadAsync();
                    // Manche Aufgaben schützt Windows: Der Aufruf gelingt, ändert aber nichts.
                    if (after.Items.FirstOrDefault(i => i.Entry.Id == item.Entry.Id) is { } now && now.Entry.Enabled != on)
                        return new(false, $"„{name}“ ist unverändert, das System hat die Änderung nicht übernommen.");
                    return Result(after, $"„{name}“ {(on ? "eingeschaltet" : "ausgeschaltet")}.");
                case "run":
                    if (item.Run is not { } run) return new(false, item.Entry.Note ?? "Dieser Eintrag lässt sich hier nicht starten.");
                    await run();
                    return Result(await ReadAsync(), $"„{name}“ gestartet.");
                default:
                    return new(false, "Unbekannte Aktion.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException or Win32Exception or System.Security.SecurityException)
        {
            return new(false, ex.Message);
        }
        finally { One.Release(); }
    }

    /// <summary>Liest einen Teil. Klappt das nicht, fehlt nur dieser, und die Seite nennt den Grund.</summary>
    internal static async Task PartAsync(string name, List<string> notes, Func<Task> read)
    {
        try { await read(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TimeoutException or IOException or UnauthorizedAccessException or Win32Exception or System.Security.SecurityException or System.Text.Json.JsonException)
        {
            notes.Add($"{name}: {(ex.Message.Length > 200 ? ex.Message[..200] : ex.Message)}");
        }
    }

    internal static string Clip(string text, int max = 400) => text.Length > max ? text[..max] : text;
    internal static string? Text(string? text, int max = 400) => string.IsNullOrWhiteSpace(text) ? null : Clip(text.Trim(), max);
}
