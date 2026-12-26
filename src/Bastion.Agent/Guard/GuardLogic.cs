using Bastion.Shared.Contracts;

namespace Bastion.Agent.Guard;

public enum GuardService { Missing, Stopped, Changing, Running }

/// <summary>Was der Wächter bei einer Prüfung sieht.</summary>
/// <param name="Disabled">Der Dienst ist deaktiviert, so lässt er sich nicht starten.</param>
/// <param name="Blocked">Pausiert, wird deinstalliert oder gerade aktualisiert.</param>
/// <param name="Pid">Prozess des Dienstes, wenn er läuft.</param>
/// <param name="Hangs">So oft stand er in den letzten 24 Stunden schon still.</param>
public sealed record GuardLook(DateTimeOffset Now, DateTimeOffset Boot, GuardService Service, bool Disabled, bool Blocked, int Pid, GuardEnd? End, GuardAlive? Alive, int Hangs);

public enum GuardAct { Nothing, Start, Kill }

/// <param name="Reason">Siehe <see cref="GuardReason"/>; null, wenn dieser Ausfall schon notiert ist.</param>
public sealed record GuardStep(GuardAct Act, string? Reason = null, DateTimeOffset? Since = null);

/// <summary>
/// Entscheidet, wann der Wächter unter Windows eingreift (ab 0.88.0). Er startet den Agent auch, wenn ihn jemand beendet hat. Aus bleibt er nur bei
/// pausiertem Wächter oder deaktiviertem Dienst. Gezählt werden Prüfungen statt der Uhrzeit, damit weder der Ruhezustand noch
/// eine umgestellte Uhr als Ausfall gilt.
/// </summary>
public sealed class GuardLogic
{
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    /// <summary>Nach einem Absturz startet zuerst Windows selbst den Dienst, spätestens nach 60 Sekunden.</summary>
    private static readonly int CrashTicks = Ticks(TimeSpan.FromMinutes(1.5));
    /// <summary>Kürzer als der Abstand der geplanten Aufgabe: Wurden beide Dienste beendet, läuft der Agent trotzdem nach gut fünf Minuten.</summary>
    internal static readonly TimeSpan DownLimit = TimeSpan.FromMinutes(4);
    private static readonly int DownTicks = Ticks(DownLimit);
    private static readonly int ChangingTicks = Ticks(TimeSpan.FromMinutes(5));
    /// <summary>Das Inventar sammelt der Agent zwischen zwei Lebenszeichen, auf langsamen Geräten dauert das einige Minuten.</summary>
    internal static readonly TimeSpan HangLimit = TimeSpan.FromMinutes(30), HangMax = TimeSpan.FromHours(4);

    private static int Ticks(TimeSpan time) => (int)Math.Ceiling(time / Every);

    private int _down, _changing, _still, _up, _attempts, _wait;
    private bool _noted;
    private DateTimeOffset? _since;
    private (int Pid, long Beat) _beat;

    /// <summary>Hilft der Neustart nicht, wartet der Wächter jedes Mal doppelt so lange.</summary>
    internal static TimeSpan LimitFor(int hangs) => TimeSpan.FromTicks(Math.Min(HangLimit.Ticks << Math.Min(hangs, 8), HangMax.Ticks));

    public GuardStep Next(GuardLook look)
    {
        if (look.Blocked || look.Service == GuardService.Missing)
        {
            Reset();
            return new(GuardAct.Nothing);
        }
        switch (look.Service)
        {
            case GuardService.Changing:
                _still = 0;
                if (++_changing < ChangingTicks) return new(GuardAct.Nothing);
                _changing = 0;
                return new(GuardAct.Kill); // was danach geschieht, entscheidet die nächste Prüfung
            case GuardService.Running:
                return Running(look);
            default:
                return Stopped(look);
        }
    }

    private void Reset()
    {
        (_down, _changing, _still, _up, _attempts, _wait, _noted, _since) = (0, 0, 0, 0, 0, 0, false, null);
    }

    private GuardStep Running(GuardLook look)
    {
        (_changing, _down, _noted, _since) = (0, 0, false, null);
        if (++_up >= DownTicks) (_attempts, _wait) = (0, 0);
        // Ein Agent vor 0.88.0, etwa nach einem zurückgenommenen Update, schreibt keine Lebenszeichen. Dann steht hier noch die Nummer des vorigen.
        if (look.Alive is not { } alive || alive.Pid != look.Pid || (alive.Pid, alive.Beat) != _beat)
        {
            _beat = (look.Alive?.Pid ?? 0, look.Alive?.Beat ?? 0);
            _still = 0;
            return new(GuardAct.Nothing);
        }
        if (++_still < Ticks(LimitFor(look.Hangs))) return new(GuardAct.Nothing);
        var since = look.Now - _still * Every;
        _still = 0;
        return new(GuardAct.Kill, GuardReason.Hung, since);
    }

    private GuardStep Stopped(GuardLook look)
    {
        (_changing, _still, _up) = (0, 0, 0);
        // Was von vor dem Einschalten stammt, zählt nicht.
        var end = look.End is { } e && e.Utc > look.Boot ? e : null;
        if (look.Disabled)
        {
            _down = 0;
            return new(GuardAct.Nothing);
        }
        var crashed = end is null && look.Alive is { } alive && alive.Utc > look.Boot;
        _since ??= look.Now;
        // Lief auch der Wächter nicht, ist ein Teil der Zeit schon um.
        var late = end?.Why == GuardEnd.Stop && look.Now - end.Utc >= DownLimit;
        if (++_down < (crashed || end?.Why == GuardEnd.Guard ? CrashTicks : DownTicks) && !late) return new(GuardAct.Nothing);
        if (_wait > 0) { _wait--; return new(GuardAct.Nothing); }
        _attempts++;
        _wait = Ticks(TimeSpan.FromMinutes(Math.Min(60, 1 << Math.Min(_attempts, 6))));
        var reason = _noted || end?.Why == GuardEnd.Guard ? null : crashed ? GuardReason.Crashed : end?.Why is GuardEnd.Restart or GuardEnd.Stop ? GuardReason.Stopped : GuardReason.Boot;
        _noted = true;
        return new(GuardAct.Start, reason, late ? end!.Utc : _since);
    }
}
