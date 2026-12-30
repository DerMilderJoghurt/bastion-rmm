using Bastion.Shared.Contracts;

namespace Bastion.Agent.Interface;

/// <summary>Wer am anderen Ende der Pipe sitzt. Das sagt Windows, nicht das Fenster.</summary>
public sealed record InterfaceCaller(uint? Session, string Account);

/// <summary>Anfrage des Fensters, eine JSON-Zeile. Op: state, device, software, updates, inventory, scan, install, kiosk, kioskstart, actions, actionstart, home, report, restartplan, quiet, endremote, remote, remotelogo, answer, chat, chatread, chatsend, chatwait, chattyping, chatfile, chatget, chatopen, chatnotice, chatlater, chatlock, notice, noticelogo, noticeok, restart, restartlogo, restartanswer, noticereply.</summary>
/// <param name="Id">Bei kioskstart die Gruppe aus der Liste, bei actionstart der Knopf, bei restartplan der Zeitpunkt (leer = absagen), bei quiet die Minuten (0 = beenden).</param>
/// <param name="Text">Bei kioskstart Aktion und Paket („install winget:Mozilla.Firefox“), bei actionstart die Antworten als JSON, bei chatsend die Nachricht, bei chatfile der Name der Datei.</param>
/// <param name="Size">Bei chatfile: So viele Bytes folgen, sobald der Agent mit ok geantwortet hat.</param>
public sealed record InterfaceRequest(string? Op, string? Id = null, string? Text = null, long Size = 0);

/// <summary>Programme im Kiosk (ab 0.96.0). Error wie bei <see cref="InterfaceResult"/>.</summary>
public sealed record InterfaceKiosk(bool Ok, IReadOnlyList<KioskGroupDto>? Groups = null, string? Error = null);

/// <summary>Knöpfe für den Benutzer (ab 0.106.0). Error wie bei <see cref="InterfaceResult"/>.</summary>
public sealed record InterfaceActionList(bool Ok, IReadOnlyList<UserActionDto>? Actions = null, string? Error = null);

/// <summary>Bereich „Übersicht“ (ab 0.108.0). Error wie bei <see cref="InterfaceResult"/>, bei offline kommt dazu der letzte bekannte Stand.</summary>
/// <param name="Quiet">Bis dahin gilt „Bitte nicht stören“, null = aus.</param>
public sealed record InterfaceHome(bool Ok, WindowHomeDto? Home = null, DateTimeOffset? Quiet = null, string? Error = null);

/// <summary>Antwort auf „chatget“. Ist sie ok, folgen genau so viele Bytes.</summary>
public sealed record InterfaceFile(bool Ok, long Size = 0, string? Error = null);

/// <summary>Antwort auf eine Aktion. Error: denied, offline, busy, wait, none oder ein Text.</summary>
public sealed record InterfaceResult(bool Ok, string? Error = null);

/// <param name="Quit">Das Fenster soll sich beenden: ausgeschaltet oder der Agent wird entfernt.</param>
/// <param name="Shared">Terminalserver. Ein VPN gilt dort für alle Benutzer, deshalb zeigt das Fenster keins.</param>
/// <param name="Unread">Ungelesene Nachrichten im Chat.</param>
/// <param name="Title">Name statt „Bastion Agent“ (ab 0.77.0), wie Untertitel und Symbole aus dem Branding.</param>
/// <param name="IconId">Ändert sich mit den Symbolen, leer = keine eigenen.</param>
/// <param name="Program">Aktuelle Programmdatei. Läuft eine ältere, beendet sie sich und der Agent startet die neue.</param>
public sealed record InterfaceState(bool Quit, string? Program = null, IReadOnlyList<string>? Sections = null, bool CanInstall = false, string Company = "", string Color = "",
    string LogoId = "", string Version = "", string Host = "", bool Online = false, DateTimeOffset? Inventory = null, bool InventoryRunning = false,
    InterfaceUpdates? Updates = null, IReadOnlyList<InterfaceRemote>? Remote = null, bool Shared = false, int Unread = 0, bool Pinned = false,
    string Title = "", string Subtitle = "", string IconId = "");

/// <param name="Job">Laufender Auftrag wie in <see cref="UpdateStateDto"/>.</param>
public sealed record InterfaceUpdates(DateTimeOffset? Scanned, int Pending, string? Job, int Progress, string? Error, bool Reboot);

public sealed record InterfaceRemote(Guid Id, string User, DateTimeOffset Since);

/// <summary>Angaben für „Ihr Gerät“ und „Hardware“ aus der letzten Inventarisierung.</summary>
public sealed record InterfaceDevice(string Os, string OsVersion, string Architecture, string Cpu, long Memory, SystemDetailsDto? Details, HardwareDto? Hardware,
    IReadOnlyList<DriveDto>? Drives, IReadOnlyList<NetworkAdapterDto>? Network, string? PublicIp, string Account);

public sealed record InterfaceSoftware(string Name, string? Version, string? Publisher, string Source);

public sealed record InterfaceUpdate(string Title, string? Kb, string? Category, string Status, DateTimeOffset? Date, long? Size);
public sealed record InterfaceUpdateLists(string? Source, IReadOnlyList<InterfaceUpdate> Pending, IReadOnlyList<InterfaceUpdate> History);
