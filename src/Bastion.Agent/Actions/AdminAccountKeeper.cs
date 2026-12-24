using System.Text.Json;
using Bastion.Shared.Contracts;
using Microsoft.Extensions.Options;

namespace Bastion.Agent.Actions;

/// <summary>Was der Agent sich über das eigene Admin-Konto merkt, nie das Kennwort.</summary>
/// <param name="Identity">SID bzw. Benutzernummer.</param>
/// <param name="Hide">Bei der Windows-Anmeldung ausblenden.</param>
/// <param name="OnDemand">Nur eingeschaltet, solange es jemand braucht.</param>
/// <param name="OfflineMinutes">Ohne Verbindung zum Server nach so vielen Minuten einschalten, 0 = nie.</param>
/// <param name="OpenUntil">Bis dahin hat jemand das Konto freigegeben.</param>
/// <param name="Offline">Es ist gerade wegen der fehlenden Verbindung offen.</param>
public sealed record OwnAccountState(string Account, string Identity, bool Hide = false, bool OnDemand = false, int OfflineMinutes = 0, DateTimeOffset? OpenUntil = null, bool Offline = false, IReadOnlyList<AdminAccessEvent>? Events = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Restricted => Hide || OnDemand;
}

/// <summary>
/// Blendet das eigene Admin-Konto aus und schaltet es ab, solange es niemand braucht (ab 0.75.0). Das macht der Agent allein: Die Zeit endet auch
/// ohne Server und nach einem Neustart, und ohne Verbindung öffnet er das Konto nach der eingestellten Zeit selbst.
/// </summary>
public sealed class AdminAccountKeeper(IOptions<AgentOptions> options, TimeProvider time, ILogger<AdminAccountKeeper> logger) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(15), MaxOpen = TimeSpan.FromHours(24);
    /// <summary>Nur einer arbeitet am Konto, auch <see cref="AdminAccountActions"/>.</summary>
    internal readonly SemaphoreSlim Gate = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private string StateFile => Path.Combine(options.Value.DataDirectory, "admin-access.json");
    private volatile bool _connected;
    private TimeSpan _offline;
    /// <summary>Zuletzt hergestellter Zustand; null = noch nicht hergestellt oder unklar.</summary>
    private (string Identity, bool Active, bool Hidden)? _applied;
    private AdminAccessDto? _last, _reported;

    /// <summary>Meldet dem Server den Stand. Nur gesetzt, solange die Verbindung steht.</summary>
    public Func<AdminAccessDto, Task>? Report { get; private set; }

    public void Connected(Func<AdminAccessDto, Task> report) { Report = report; _reported = null; _connected = true; Wake(); }
    public void Disconnected() { _connected = false; Report = null; }
    private void Wake() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try
        {
            var last = time.GetTimestamp();
            while (true)
            {
                await _wake.WaitAsync(Every, ct);
                var passed = time.GetElapsedTime(last);
                last = time.GetTimestamp();
                // Schlief das Gerät, zählt das nicht als fehlende Verbindung: Nach dem Aufwachen braucht der Agent erst ein paar Sekunden.
                _offline = _connected ? TimeSpan.Zero : _offline + (passed > Every * 2 ? Every * 2 : passed);
                try { await TickAsync(ct); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "Admin-Konto nicht geprüft"); }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        if (!File.Exists(StateFile)) return;
        await Gate.WaitAsync(ct);
        try { await ApplyAsync(); }
        finally { Gate.Release(); }
        if (Report is not { } report || Load() is not { } own) return;
        var now = _last;
        if (now is null || own.Events is not { Count: > 0 } && Same(now, _reported)) return;
        var events = own.Events ?? [];
        try { await report(now with { Events = events }); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogDebug("Stand des Admin-Kontos nicht gemeldet: {Message}", ex.Message); return; }
        _reported = now;
        if (events.Count == 0) return;
        await Gate.WaitAsync(ct);
        try { if (Load() is { } latest) Save(latest with { Events = (latest.Events ?? []).Except(events).ToList() }); }
        finally { Gate.Release(); }
    }
    private static bool Same(AdminAccessDto a, AdminAccessDto? b) => b is not null && a with { Events = null } == b with { Events = null };

    internal OwnAccountState? Load()
    {
        try { return File.Exists(StateFile) ? JsonSerializer.Deserialize<OwnAccountState>(File.ReadAllText(StateFile)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Über eine Zwischendatei: Fällt mittendrin der Strom aus, bleibt der alte Stand lesbar.</summary>
    internal void Save(OwnAccountState state)
    {
        var temp = StateFile + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(state));
        File.Move(temp, StateFile, overwrite: true);
    }

    /// <summary>Soll das Konto jetzt benutzbar sein?</summary>
    internal static (bool Open, bool Offline) Decide(OwnAccountState own, DateTimeOffset now, TimeSpan offline)
    {
        if (!own.Restricted) return (true, false);
        // Liegt das Ende unmöglich weit weg, hat jemand die Uhr verstellt.
        var chosen = own.OpenUntil is { } until && until > now && until - now <= MaxOpen;
        var alone = own.OfflineMinutes > 0 && offline >= TimeSpan.FromMinutes(own.OfflineMinutes);
        return (chosen || alone, alone && !chosen);
    }

    /// <summary>Stellt den gewünschten Zustand her. Der Aufrufer hält <see cref="Gate"/>.</summary>
    /// <param name="fresh">Am Konto wurde gerade etwas geändert, der alte Stand gilt nicht mehr.</param>
    internal async Task<AdminAccessDto?> ApplyAsync(bool fresh = false)
    {
        if (Load() is not { } own) return null;
        if (LocalUserActions.IsDomainController()) return null;
        if (fresh) _applied = null;
        var (open, offline) = Decide(own, time.GetUtcNow(), _offline);
        bool active = !own.OnDemand || open, hidden = own.Hide && !open && OperatingSystem.IsWindows();
        // Wer gerade damit arbeitet, wird nicht ausgesperrt.
        if (!open && _applied != (own.Identity, active, hidden) && OwnAccount.LoggedOn(own.Account)) return _last = new(true, false, Closing: true);
        string? problem = null;
        if (_applied != (own.Identity, active, hidden))
        {
            problem = await OwnAccount.SetAccessAsync(own.Account, own.Identity, active, hidden);
            if (problem is null)
            {
                _applied = (own.Identity, active, hidden);
                logger.LogInformation("Admin-Konto {Account}: {Active}{Hidden}{Offline}", own.Account, active ? "eingeschaltet" : "ausgeschaltet", hidden ? ", ausgeblendet" : "", offline ? ", ohne Verbindung zum Server" : "");
            }
            else logger.LogWarning("Admin-Konto {Account} nicht umgestellt: {Problem}", own.Account, problem);
        }
        if (problem is null)
        {
            var events = own.Events?.ToList() ?? [];
            var now = time.GetUtcNow();
            if (offline && !own.Offline) events.Add(new(AdminAccessEvents.OfflineOpen, now));
            if (!offline && own.Offline) events.Add(new(AdminAccessEvents.OfflineClosed, now));
            var over = own.OpenUntil is not null && !open;
            if (over && !own.Offline) events.Add(new(AdminAccessEvents.Closed, now));
            if (offline != own.Offline || over) Save(own with { Offline = offline, OpenUntil = open ? own.OpenUntil : null, Events = events.TakeLast(50).ToList() });
        }
        return _last = problem is null ? new(active, hidden) : new(_last?.Active ?? true, _last?.Hidden ?? false, Problem: problem);
    }

    /// <summary>Der Agent geht vom Gerät: Danach kümmert sich niemand mehr um das Konto, also bleibt es benutzbar.</summary>
    public async Task ReleaseAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (Load() is not { Restricted: true } own) return;
            Save(own with { Hide = false, OnDemand = false, OpenUntil = null });
            await ApplyAsync(fresh: true);
        }
        finally { Gate.Release(); }
    }
}
