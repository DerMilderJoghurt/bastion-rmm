using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bastion.Shared.Contracts;

namespace Bastion.Agent.Actions;

/// <summary>
/// Mehrere Programme nacheinander (ab Agent 0.75.0): Stand je Programm, der gerade laufende Schritt und ein Balken, der nur so viel
/// behauptet, wie bekannt ist. 0 heißt „Dauer unbekannt“, die Weboberfläche lässt den Balken dann laufen.
/// </summary>
internal sealed partial class UpdateRuns
{
    private readonly Lock _gate = new();
    private List<UpdateRunDto> _list = [];
    private int _index = -1;
    private double _part;
    private string _doing = "", _tail = "";
    private string? _step;

    public IReadOnlyList<UpdateRunDto> List() { lock (_gate) return [.. _list]; }
    public void Clear() { lock (_gate) { _list = []; _index = -1; } }

    public void Plan(IEnumerable<(string Id, string Name)> items)
    {
        lock (_gate) { _list = [.. items.Select(i => new UpdateRunDto(i.Id, i.Name, "waiting"))]; _index = -1; }
    }

    /// <param name="doing">Ganzer Satz ohne Punkt, z. B. „Editor wird übernommen“.</param>
    public void Begin(int index, string doing)
    {
        lock (_gate) { _index = index; _doing = doing; _part = 0; _step = null; _tail = ""; _list[index] = _list[index] with { State = "running" }; }
    }

    public void End(string? error)
    {
        lock (_gate)
        {
            if (_index < 0) return;
            _list[_index] = _list[_index] with { State = error is null ? "done" : "failed", Text = error };
            _index = -1;
        }
    }

    /// <summary>Liest aus der Ausgabe mit, was das Programm gerade macht. Gibt an, ob sich etwas geändert hat.</summary>
    public bool Read(string text)
    {
        lock (_gate)
        {
            if (_index < 0) return false;
            // Eine Zeile kann in mehreren Stücken ankommen.
            var all = _tail + text;
            _tail = all[(all.LastIndexOfAny(['\n', '\r']) + 1)..];
            if (_tail.Length > 400) _tail = "";
            var changed = false;
            foreach (var line in all.Split('\n', '\r').Where(l => l.Length > 0))
            {
                if (StepOf(line) is { } step && step != _step)
                {
                    _step = step;
                    // Beim Installieren meldet kein Paketprogramm einen Anteil.
                    _part = _list.Count == 1 ? 0 : step == Installing ? Math.Max(_part, .7) : _part;
                    changed = true;
                }
                if (_step == Downloading && ShareOf(line) is { } share && share > _part / (_list.Count == 1 ? 1 : .7)) { _part = _list.Count == 1 ? share : share * .7; changed = true; }
            }
            if (changed) _list[_index] = _list[_index] with { Text = _step };
            return changed;
        }
    }

    /// <summary>Anteil am ganzen Auftrag in Prozent und der Satz daneben.</summary>
    public (int Percent, string Text) Now(int share = 100)
    {
        lock (_gate)
        {
            if (_index < 0) return (0, "");
            var step = _step is null ? "" : $": {_step}{(_step == Downloading && _list.Count == 1 && _part > 0 ? $" ({(int)(_part * 100)} %)" : "")}";
            return ((int)(share * (_index + _part) / _list.Count), $"{_doing}{(_list.Count > 1 ? $" ({_index + 1} von {_list.Count})" : "")}{(step.Length > 0 ? step : " …")}");
        }
    }

    private const string Downloading = "wird heruntergeladen", Installing = "wird installiert";

    internal static string? StepOf(string line)
        => line.Contains("wird wieder gestartet") ? "wird wieder gestartet"
            : line.Contains("wird beendet …") ? "wird beendet"
            : line.Contains("Katalog von Homebrew wird geprüft") ? "Katalog wird geprüft"
            : Download().IsMatch(line) ? Downloading
            : Verify().IsMatch(line) ? "Download wird geprüft"
            : Install().IsMatch(line) ? Installing : null;

    [GeneratedRegex(@"^\s*(==> )?(Downloading|Fetching|Wird heruntergeladen|Herunterladen)|wird heruntergeladen", RegexOptions.IgnoreCase)] private static partial Regex Download();
    [GeneratedRegex(@"^\s*(==> )?(Verifying|Successfully verified|Der Installer-Hash wurde)", RegexOptions.IgnoreCase)] private static partial Regex Verify();
    [GeneratedRegex(@"^\s*(==> )?(Installing|Upgrading|Moving App|Purging|Removing App|Starting package install|Paketinstallation wird gestartet|Unpacking|Installation des Pakets)|wird installiert", RegexOptions.IgnoreCase)] private static partial Regex Install();

    /// <summary>„45 %“ oder „12.0 MB / 34.0 MB“ als Anteil von 0 bis 1.</summary>
    internal static double? ShareOf(string line)
    {
        if (Percent().Matches(line).LastOrDefault() is { } p && double.TryParse(p.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture, out var percent) && percent <= 100) return percent / 100;
        if (Sizes().Match(line) is not { Success: true } s) return null;
        static double Bytes(string number, string unit) => double.TryParse(number.Replace(',', '.'), CultureInfo.InvariantCulture, out var n) ? n * (unit[0] switch { 'K' or 'k' => 1e3, 'M' => 1e6, 'G' => 1e9, _ => 1 }) : 0;
        var (done, all) = (Bytes(s.Groups[1].Value, s.Groups[2].Value), Bytes(s.Groups[3].Value, s.Groups[4].Value));
        return all > 0 && done <= all ? done / all : null;
    }

    [GeneratedRegex(@"(?<![\d.,])(\d{1,3}(?:[.,]\d+)?)\s?%")] private static partial Regex Percent();
    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)\s?([KkMG]?B)\s*/\s*(\d+(?:[.,]\d+)?)\s?([KkMG]?B)")] private static partial Regex Sizes();
}

/// <summary>
/// Was Bastion selbst eingespielt hat, für den Verlauf (ab Agent 0.75.0). winget, Homebrew und die weiteren Quellen führen selbst keinen.
/// </summary>
internal sealed class UpdateSuccesses(string file)
{
    private const int Max = 200;
    private readonly Lock _gate = new();
    private List<UpdateDto>? _list;

    public List<UpdateDto> List() { lock (_gate) return [.. Load()]; }

    public void Record(UpdateDto update)
    {
        lock (_gate)
        {
            var list = Load();
            list.Insert(0, update);
            if (list.Count > Max) list.RemoveRange(Max, list.Count - Max);
            try { File.WriteAllText(file, JsonSerializer.Serialize(list)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private List<UpdateDto> Load()
    {
        if (_list is not null) return _list;
        try { if (File.Exists(file)) _list = JsonSerializer.Deserialize<List<UpdateDto>>(File.ReadAllText(file)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return _list ??= [];
    }
}
