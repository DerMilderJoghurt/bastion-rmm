namespace Bastion.Shared.Contracts;

/// <summary>Zustand einer Anmeldung am Gerät. Die Reihenfolge der Werte ist auch die der Anzeige.</summary>
public static class SessionStates
{
    public const string Active = "active", Locked = "locked", Disconnected = "disconnected";
    public static readonly IReadOnlyList<string> All = [Active, Locked, Disconnected];
}

/// <summary>Ein am Gerät angemeldeter Benutzer (Agent ab 0.78.0).</summary>
/// <param name="Since">Seit wann er in diesem Zustand ist, null = schon vor dem Start des Agents.</param>
public sealed record DeviceSessionDto(string User, string State, DateTimeOffset? Since);

/// <summary>Wer gerade angemeldet ist. Kommt nach dem Verbinden und bei jeder Änderung sofort.</summary>
/// <param name="EmptySince">Seit wann niemand angemeldet ist, null = jemand ist da oder nicht bekannt.</param>
public sealed record DeviceSessionsDto(IReadOnlyList<DeviceSessionDto> Users, DateTimeOffset? EmptySince)
{
    public const int Max = 100;
}
