using System.Runtime.Versioning;
using System.Text.Json;
using Bastion.Agent.Platform;
using Bastion.Shared.Contracts;
using Microsoft.Win32;

namespace Bastion.Agent.Actions;

/// <summary>
/// Vorgaben aus dem Patchmanagement (ab 0.94.0): Installiert Bastion die Updates, dürfen Windows Update und Benutzer nicht dazwischenkommen. Der Agent schaltet
/// dafür die automatischen Updates per Richtlinie aus und merkt sich, was vorher eingestellt war. Ein eingetragener WSUS bleibt unberührt.
/// </summary>
public static class WindowsAutomatic
{
    private const string Policy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", Au = Policy + @"\AU", Value = "NoAutoUpdate";

    /// <param name="Hold">Die automatischen Updates sind aus, weil Bastion es so will.</param>
    /// <param name="Before">Wert von NoAutoUpdate davor, null = es gab keinen.</param>
    internal sealed record State(bool Hold = false, int? Before = null, IReadOnlyList<string>? Blocked = null);

    private static readonly Lock Gate = new();
    private static State? _state;
    private static string FilePath => Path.Combine(AgentPaths.DefaultDataDirectory(), "patch-state.json");

    private static State Read()
    {
        lock (Gate)
        {
            if (_state is not null) return _state;
            try { return _state = File.Exists(FilePath) ? JsonSerializer.Deserialize<State>(File.ReadAllText(FilePath)) ?? new() : new(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
        }
    }

    private static void Write(State state)
    {
        lock (Gate)
        {
            // Erst auf die Platte: Ginge der alte Wert verloren, ließe er sich nie wiederherstellen.
            var fresh = FilePath + ".neu";
            File.WriteAllText(fresh, JsonSerializer.Serialize(state));
            File.Move(fresh, FilePath, overwrite: true);
            _state = state;
        }
    }

    /// <summary>Kennungen der gesperrten Updates.</summary>
    public static IReadOnlySet<string> Blocked() => (Read().Blocked ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sind die automatischen Updates gerade wegen Bastion aus? Dreht eine Gruppenrichtlinie den Wert zurück, false, bis <see cref="AutomaticKeeper"/> ihn wieder setzt.</summary>
    public static bool? Held() => OperatingSystem.IsWindows() ? Read().Hold && Current() == 1 : null;

    /// <summary>Ist per Richtlinie ein WSUS eingetragen? Dann bestimmt der, welche Updates das Gerät sieht.</summary>
    public static bool? Wsus()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var policy = Registry.LocalMachine.OpenSubKey(Policy);
        using var au = Registry.LocalMachine.OpenSubKey(Au);
        return policy?.Text("WUServer") is { Length: > 0 } && au?.GetValue("UseWUServer") as int? == 1;
    }

    [SupportedOSPlatform("windows")]
    private static int? Current()
    {
        using var au = Registry.LocalMachine.OpenSubKey(Au);
        return au?.GetValue(Value) as int?;
    }

    /// <param name="changed">Danach neu suchen: Mit einer Richtlinie kommen Updates für andere Microsoft-Produkte dazu.</param>
    /// <param name="say">Schreibt ins Log, was sich wirklich geändert hat.</param>
    [SupportedOSPlatform("windows")]
    public static AgentActionResult Apply(IReadOnlyDictionary<string, string> args, Action changed, Action<string> say)
    {
        State before;
        var ids = (args.GetValueOrDefault("blocked") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(i => i.Length <= 128).Distinct(StringComparer.OrdinalIgnoreCase).Take(1000).ToList();
        lock (Gate)
        {
            before = Read();
            Write(Read() with { Blocked = ids });
            if (args.GetValueOrDefault("hold") == "1") Hold(); else Release();
        }
        foreach (var line in Changes(before, Read(), args.GetValueOrDefault("why"))) say(line);
        if (before.Hold != Read().Hold) changed();
        return new(true, "Übernommen.");
    }

    /// <summary>Was sich geändert hat, für das Log. Leer, wenn alles schon so war.</summary>
    /// <param name="why">Richtlinie, von der die Vorgabe kommt.</param>
    internal static IEnumerable<string> Changes(State before, State now, string? why)
    {
        var reason = string.IsNullOrWhiteSpace(why) ? "" : $" ({why})";
        if (before.Hold != now.Hold) yield return (now.Hold ? "Automatische Updates von Windows ausgeschaltet, Bastion installiert sie" : "Automatische Updates von Windows wieder eingestellt wie vorher") + reason;
        var (old, blocked) = (before.Blocked ?? [], now.Blocked ?? []);
        if (!old.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(blocked)) yield return blocked.Count switch { 0 => "Kein Windows-Update ist mehr gesperrt", 1 => "Gesperrt ist jetzt 1 Windows-Update", var n => $"Gesperrt sind jetzt {n} Windows-Updates" } + $", vorher {old.Count}";
    }

    [SupportedOSPlatform("windows")]
    private static void Hold()
    {
        var state = Read();
        var now = Current();
        // Nur beim ersten Mal: Später steht dort der eigene Wert.
        if (!state.Hold) Write(state with { Hold = true, Before = now });
        if (now != 1) Set();
    }

    [SupportedOSPlatform("windows")]
    private static void Set()
    {
        using var au = Registry.LocalMachine.CreateSubKey(Au);
        au.SetValue(Value, 1, RegistryValueKind.DWord);
    }

    /// <summary>Gilt die Vorgabe, aber der Wert fehlt oder ist anders?</summary>
    internal static bool Lost(State state, int? now) => state.Hold && now != 1;

    /// <summary>Setzt den Wert wieder, wenn ihn inzwischen jemand geändert hat, etwa eine Gruppenrichtlinie oder ein anderes Werkzeug. true = das war nötig.</summary>
    [SupportedOSPlatform("windows")]
    public static bool Keep()
    {
        lock (Gate)
        {
            if (!Lost(Read(), Current())) return false;
            Set();
            return true;
        }
    }

    /// <summary>Stellt wieder her, was vor Bastion eingestellt war. Auch beim Deinstallieren.</summary>
    /// <returns>false = es gab nichts wiederherzustellen.</returns>
    public static bool Release()
    {
        if (!OperatingSystem.IsWindows()) return false;
        lock (Gate)
        {
            var state = Read();
            if (!state.Hold) return false;
            // Hat inzwischen jemand anderes den Wert geändert, gilt dessen Einstellung.
            if (Current() == 1)
            {
                using (var au = Registry.LocalMachine.OpenSubKey(Au, writable: true))
                    if (state.Before is { } before) au?.SetValue(Value, before, RegistryValueKind.DWord); else au?.DeleteValue(Value, throwOnMissingValue: false);
                RemoveIfEmpty(Au);
                RemoveIfEmpty(Policy);
            }
            Write(state with { Hold = false, Before = null });
            return true;
        }
    }

    /// <summary>
    /// Gilt eine Richtlinie, sucht Windows auch nach Updates für andere Microsoft-Produkte, etwa SQL Server. Der Agent sieht vor jeder Suche nach, denn ein Benutzer kann die
    /// Einstellung wieder ausschalten. Fällt die Richtlinie weg, bleibt sie an.
    /// </summary>
    /// <returns>true = war aus und ist jetzt an.</returns>
    [SupportedOSPlatform("windows")]
    public static async Task<bool> ProductsAsync()
    {
        State state;
        lock (Gate) state = Read();
        if (!state.Hold || !Products(state, await WindowsProducts.OtherProductsAsync())) return false;
        if (await WindowsProducts.EnableAsync() is { } error) throw new InvalidOperationException(error);
        return true;
    }

    /// <summary>Für das Log.</summary>
    internal const string ProductsOn = "„Updates für andere Microsoft-Produkte“ war aus. Für das Gerät gilt eine Patch-Richtlinie, der Agent hat es eingeschaltet";

    /// <summary>Muss der Agent die Einstellung einschalten?</summary>
    /// <param name="found">Siehe <see cref="WindowsProducts.OtherProductsAsync"/>: null = eingeschaltet, ohne Aktion = ein WSUS oder eine Gruppenrichtlinie bestimmt.</param>
    internal static bool Products(State state, ExtraUpdateDto? found) => state.Hold && found?.Action is not null;

    [SupportedOSPlatform("windows")]
    private static void RemoveIfEmpty(string path)
    {
        using (var key = Registry.LocalMachine.OpenSubKey(path)) if (key is null || key.ValueCount > 0 || key.SubKeyCount > 0) return;
        Registry.LocalMachine.DeleteSubKey(path, throwOnMissingSubKey: false);
    }
}
