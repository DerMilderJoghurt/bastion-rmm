namespace Bastion.Agent.Remote;

/// <summary>
/// Hält die Eingabesperre der Fernwartung und lässt sie im Zweifel fallen: Antwortet der Browser nicht mehr oder drückt der Benutzer am Gerät
/// Strg+Alt+Entf, ist die Eingabe wieder frei. <see cref="Alive"/> und <see cref="Hangs"/> dürfen von jedem Thread kommen, der Rest nur vom
/// Eingabe-Thread.
/// </summary>
internal sealed class InputLockKeeper(IInputBlocker blocker, TimeProvider? time = null)
{
    /// <summary>Der Zustand für den Browser. <paramref name="Reason"/> steht nur da, wenn etwas anders kam als verlangt.</summary>
    internal readonly record struct Report(bool On, string? Reason);

    /// <summary>So lange darf der Browser schweigen, bis die Sperre fällt.</summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    /// <summary>Danach bricht die Sitzung ab, danach der ganze Prozess.</summary>
    internal static readonly TimeSpan Overdue = TimeSpan.FromSeconds(26), Hopeless = TimeSpan.FromSeconds(34);
    private static readonly TimeSpan AskEvery = TimeSpan.FromSeconds(5), RenewEvery = TimeSpan.FromSeconds(1), OwnKeysFor = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private volatile bool _on;
    private long _alive, _asked, _renewed;
    private long? _ownKeys;

    public Report State() => new(_on, null);

    public Report Lock()
    {
        if (_on) return State();
        if (blocker.Block(renew: false) is { } reason) return new(false, reason);
        Volatile.Write(ref _alive, _asked = _renewed = _time.GetTimestamp());
        _on = true;
        return State();
    }

    public Report Unlock(string? reason)
    {
        if (_on)
        {
            blocker.Release();
            _on = false;
        }
        return new(false, reason);
    }

    public void Alive() => Volatile.Write(ref _alive, _time.GetTimestamp());

    /// <summary>Der Techniker löst selbst Strg+Alt+Entf aus.</summary>
    public void OwnKeys() => _ownKeys = _time.GetTimestamp();

    public bool Hangs(TimeSpan limit) => _on && _time.GetElapsedTime(Volatile.Read(ref _alive)) > limit;

    /// <summary>In jeder Runde aufrufen. Liefert, was der Browser jetzt erfahren soll.</summary>
    public Report? Tick(bool desktopSwitched)
    {
        if (!_on) return null;
        if (Hangs(Patience)) return Unlock("Die Verbindung zum Browser war unterbrochen. Maus und Tastatur am Gerät sind wieder frei.");
        if (desktopSwitched)
        {
            var own = _ownKeys is { } at && _time.GetElapsedTime(at) < OwnKeysFor;
            if (!blocker.KeepsAfterSwitch(own)) return Unlock("Am Gerät wurde Strg+Alt+Entf gedrückt oder der Bildschirm gesperrt. Maus und Tastatur sind dort wieder frei.");
            _renewed = 0;
        }
        // Windows löst die Sperre in manchen Fällen selbst. Erneuern schadet nie.
        if (_renewed == 0 || _time.GetElapsedTime(_renewed) >= RenewEvery)
        {
            var must = _renewed == 0;
            _renewed = _time.GetTimestamp();
            if (blocker.Block(renew: true) is { } reason && must) return Unlock(reason);
        }
        if (_time.GetElapsedTime(_asked) < AskEvery) return null;
        _asked = _time.GetTimestamp();
        return State();
    }

    public void End()
    {
        try { Unlock(null); } catch (Exception) { } // der Prozess endet ohnehin, dann ist die Eingabe frei
    }
}
