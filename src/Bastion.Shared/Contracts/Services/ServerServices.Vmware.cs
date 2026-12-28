namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    private const string OnlyVCenter = "Zurücksetzen lässt sich nur ein Alarm aus einem vCenter ab Version 7.", NeedsTools = "Dafür müssen in der VM die VMware Tools laufen.";

    /// <summary>
    /// Ein ESXi-Host oder ein vCenter (ab 0.105.0). Es hat keinen Agent: Bastion fragt es über das Gerät ab, das es überwacht, und zeigt es auf einer eigenen Seite wie ein Netzwerkgerät.
    /// Mit einem vCenter kommen die Alarme von dort, sonst bildet Bastion sie selbst.
    /// </summary>
    public static readonly ServerService Vmware = new("vmware", "VMware", "ESXi-Hosts und vCenter: VMs, Snapshots, Datenspeicher, Hardware und Alarme.", [],
    [
        new("alarms", "Alarme", "Es steht kein Alarm an.",
            [new("title", "Alarm"), new("detail", "Einzelheiten", "sub"), new("level", "Stufe", "badge"), new("target", "Betrifft"), new("kind", "Art"), new("since", "Seit", "date"), new("acked", "Bestätigt"), new("open", "Bearbeitung", "", true),
             Hide("ackKey"), Hide("resetKey"), Hide("alarm"), Hide("entity"), Hide("goTable"), Hide("goId"), Hide("uuids"), Hide("via"), Tone], ["level", "open"]),
        new("vms", "Virtuelle Maschinen", "Hier gibt es keine virtuellen Maschinen.",
            [new("title", "VM"), new("os", "Betriebssystem", "sub"), new("state", "Stand", "badge"), new("device", "Gerät in Bastion", "device"), new("cpu", "Prozessor", "percent"), new("memory", "Arbeitsspeicher", "percent"), new("used", "Belegt", "bytes"), new("tools", "VMware Tools"),
             new("host", "Host"), new("cores", "Kerne", "num", true), new("ram", "Zugewiesener Speicher", "bytes", true), new("promised", "Höchstens belegt", "bytes", true), new("snaps", "Snapshots", "num", true), new("name", "Name im Betriebssystem", "", true), new("ip", "IP-Adressen", "lines", true), new("mac", "MAC-Adressen", "lines", true),
             new("disks", "Laufwerke", "lines", true), new("stores", "Datenspeicher", "", true), new("networks", "Netzwerke", "", true), new("since", "Läuft seit", "date", true), new("folder", "Ordner", "", true), new("version", "Hardware-Version", "", true), new("note", "Notiz", "", true), new("question", "Wartet auf eine Antwort", "", true),
             Hide("uuid"), Hide("power"), Hide("toolsKey"), Hide("toolsOld"), Hide("consolidate"), Hide("hostId"), Tone], ["state", "host"]),
        new("snapshots", "Snapshots", "Keine VM hat einen Snapshot.",
            [new("title", "Snapshot"), new("text", "Beschreibung", "sub"), new("vm", "VM"), new("created", "Erstellt", "date"), new("size", "Belegt", "bytes"), new("state", "Stand", "badge"), new("place", "Folgt auf", "", true), Hide("vmId"), Hide("power"), Tone], ["vm"]),
        new("stores", "Datenspeicher", "Hier gibt es keine Datenspeicher.",
            [new("title", "Datenspeicher"), new("kind", "Art"), new("used", "Belegt", "percent"), new("free", "Frei", "bytes"), new("size", "Größe", "bytes"), new("promised", "Zugesagt", "percent"), new("snaps", "Davon Snapshots", "bytes"), new("vms", "VMs", "num"), new("state", "Stand", "badge"), new("hosts", "Hosts", "num", true), new("url", "Adresse", "mono", true), Hide("uuids"), Tone], ["kind", "state"]),
        new("networks", "Netzwerke", "Hier gibt es keine Netzwerke.",
            [new("title", "Netzwerk"), new("kind", "Art"), new("switch", "Switch"), new("vlan", "VLAN"), new("vms", "VMs", "num"), new("cards", "Netzwerkkarten", "lines"), new("state", "Stand", "badge"), new("host", "Host", "", true), Tone], ["kind", "switch"]),
        new("hosts", "Hosts", "Das vCenter nennt keine Hosts.",
            [new("title", "Host"), new("model", "Modell", "sub"), new("state", "Stand", "badge"), new("device", "Gerät in Bastion", "device"), new("cpu", "Prozessor", "percent"), new("memory", "Arbeitsspeicher", "percent"), new("vms", "VMs", "num"), new("cluster", "Cluster"), new("version", "Version"), new("since", "Läuft seit", "date"),
             new("cores", "Kerne", "num", true), new("ram", "Speicher gesamt", "bytes", true), new("ssh", "SSH", "", true), new("ntp", "Zeitabgleich", "", true), new("serial", "Seriennummer", "mono", true), new("bios", "BIOS", "", true), new("text", "IP-Adresse", "mono", true), Hide("uuid"), Hide("maintenance"), Hide("sshKey"), Hide("services"), Tone], ["state", "cluster"]),
        new("hardware", "Hardware", "Der Host nennt keine Werte zu seiner Hardware.",
            [new("title", "Bauteil"), new("kind", "Art"), new("value", "Wert"), new("state", "Stand", "badge"), new("text", "Meldung", "", true), new("host", "Host"), Tone], ["kind", "state"]),
        new("events", "Ereignisse", "In den letzten 14 Tagen gab es nichts Wichtiges.",
            [new("title", "Zeitpunkt", "date"), new("level", "Stufe", "badge"), new("message", "Meldung", "raw"), new("target", "Betrifft"), new("who", "Benutzer"), Tone], ["level", "target"]),
    ],
    [
        new("alarm.ack", "Bestätigen", I.Ok, "alarms") { When = "ackKey=0", Quick = true },
        new("alarm.reset", "Auf Grün zurücksetzen …", I.Again, "alarms") { When = "resetKey=1", Why = OnlyVCenter, Ok = "Zurücksetzen", Text = "Der Alarm verschwindet im vCenter, ohne dass jemand die Ursache behebt. Besteht sie weiter, meldet das vCenter ihn neu." },

        new("vm.start", "Starten", I.Play, "vms") { When = "power=off|suspended", Quick = true },
        new("vm.snapshot", "Snapshot …", I.Camera, "vms")
        {
            Quick = true, Ok = "Erstellen", Seconds = 230, Text = "Hält den jetzigen Stand fest, damit du später dorthin zurückkannst. Ein Snapshot ersetzt keine Datensicherung und wächst mit jeder Änderung in der VM.",
            Fields =
            [
                new("title", "Name", "text", Required: true, Max: 80), new("text", "Beschreibung", "text", Max: 250),
                new("memory", "Auch den Arbeitsspeicher sichern", "bool", "Die VM läuft nach dem Zurücksetzen dort weiter, wo sie jetzt steht. Das dauert länger und braucht mehr Platz. Bei ausgeschalteten VMs ohne Wirkung.", Default: "0"),
                new("quiesce", "Programme in der VM vorher schreiben lassen", "bool", "Braucht die VMware Tools. Damit sind auch Datenbanken in einem sauberen Zustand.", Default: "0", When: "memory=0"),
            ],
        },
        new("vm.reboot", "Neu starten …", I.Again, "vms") { When = "power=on;toolsKey=1", Why = NeedsTools, Danger = true, Ok = "Neu starten", Text = "Das Betriebssystem in der VM fährt sauber herunter und startet neu." },
        new("vm.shutdown", "Herunterfahren …", I.Off, "vms") { When = "power=on;toolsKey=1", Why = NeedsTools, Danger = true, Ok = "Herunterfahren", Text = "Das Betriebssystem in der VM fährt sauber herunter. Danach ist die VM aus, bis jemand sie wieder startet." },
        new("vm.tools", "VMware Tools aktualisieren …", I.Load, "vms") { When = "power=on;toolsOld=1", Ok = "Aktualisieren", Seconds = 230, Text = "Unter Windows kann die VM dabei neu starten." },
        new("vm.consolidate", "Snapshot-Dateien zusammenführen …", I.Broom, "vms") { When = "consolidate=1", Ok = "Zusammenführen", Seconds = 230, Text = "Von einem gelöschten Snapshot sind noch Dateien da. Sie zusammenzuführen kann bei großen VMs lange dauern und bremst sie so lange." },
        new("vm.suspend", "Anhalten …", I.Pause, "vms") { When = "power=on", Danger = true, Ok = "Anhalten", Seconds = 230, Text = "Die VM bleibt stehen und schreibt ihren Arbeitsspeicher auf den Datenspeicher. Nach dem Starten läuft sie dort weiter." },
        new("vm.off", "Hart ausschalten …", I.Stop, "vms") { When = "power=on|suspended", Danger = true, Ok = "Ausschalten", Text = "Wie Stecker ziehen: Was die VM gerade schreibt, geht verloren.", Warn = "Nimm das nur, wenn „Herunterfahren“ nicht geht." },
        new("vm.reset", "Hart neu starten …", I.Again, "vms") { When = "power=on", Danger = true, Ok = "Neu starten", Text = "Wie der Reset-Knopf: Was die VM gerade schreibt, geht verloren.", Warn = "Nimm das nur, wenn „Neu starten“ nicht geht." },
        new("vm.clear", "Alle Snapshots löschen …", I.Bin, "vms") { When = "snaps!=|0", Danger = true, Many = false, Ok = "Alle löschen", Seconds = 230, Text = "Der jetzige Stand der VM bleibt. Zurück auf einen früheren kannst du danach nicht mehr. Bei großen VMs kann das lange dauern und bremst sie so lange." },

        new("snap.revert", "Zurück auf diesen Stand …", I.Back, "snapshots") { Danger = true, Many = false, Ok = "Zurücksetzen", Seconds = 230, Text = "Alles, was seitdem in der VM geändert wurde, geht verloren.", Warn = "Wurde der Snapshot ohne Arbeitsspeicher erstellt, ist die VM danach aus.", Fields = [new("start", "Danach starten, wenn die VM aus ist", "bool", Default: "0")] },
        new("snap.delete", "Löschen …", I.Bin, "snapshots") { Danger = true, Ok = "Löschen", Seconds = 230, Text = "Der jetzige Stand der VM bleibt, nur der Weg zurück auf diesen Snapshot ist weg. Bei großen Snapshots kann das lange dauern und bremst die VM so lange.", Fields = [new("children", "Auch alle, die darauf folgen", "bool", Default: "0")] },

        new("store.refresh", "Neu einlesen", I.Again, "stores") { Quick = true },

        new("host.enter", "In Wartung nehmen …", I.Pause, "hosts") { When = "maintenance=0", Many = false, Danger = true, Ok = "In Wartung nehmen", Seconds = 230, Text = "Danach startet auf diesem Host keine VM mehr. Der Host geht erst in Wartung, wenn keine VM mehr darauf läuft: Fahre sie herunter oder verschiebe sie.", Fields = [new("wait", "So lange warten (Minuten)", "int", "Laufen dann noch VMs, bricht der Host ab.", Default: "10", Min: 1, Max: 1440)] },
        new("host.exit", "Wartung beenden", I.Play, "hosts") { When = "maintenance=1", Many = false },
        new("host.ssh.on", "SSH einschalten …", I.Play, "hosts") { When = "sshKey=0", Many = false, Ok = "Einschalten", Text = "Danach kann sich jeder mit einem Konto des Hosts über SSH anmelden. Schalte es wieder aus, wenn du fertig bist." },
        new("host.ssh.off", "SSH ausschalten", I.Stop, "hosts") { When = "sshKey=1", Many = false },
        new("host.restart", "Host neu starten …", I.Again, "hosts") { When = "maintenance=1", Why = "Nimm den Host zuerst in Wartung.", Danger = true, Many = false, Ok = "Neu starten", Text = "Der ganze Host startet neu. Das dauert meist fünf bis fünfzehn Minuten." },
        new("host.shutdown", "Host herunterfahren …", I.Off, "hosts") { When = "maintenance=1", Why = "Nimm den Host zuerst in Wartung.", Danger = true, Many = false, Ok = "Herunterfahren", Text = "Danach ist der Host aus. Einschalten lässt er sich nur am Gerät oder über iLO, iDRAC oder iRMC." },
    ]) { Alone = "hosts" };
}
