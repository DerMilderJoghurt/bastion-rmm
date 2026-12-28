namespace Bastion.Shared.Contracts;

public static partial class ServerServices
{
    /// <summary>Failover-Cluster von Windows. Jeder Knoten zeigt den ganzen Cluster.</summary>
    public static readonly ServerService Cluster = new("cluster", "Failover-Cluster", "Knoten, Rollen, Datenträger und Netzwerke des Clusters.", [C("ClusSvc", "Clusterdienst")],
    [
        new("nodes", "Knoten", "Der Cluster nennt keine Knoten.",
            [new("title", "Knoten"), new("device", "Gerät in Bastion", "device"), new("state", "Stand", "badge"), new("roles", "Rollen", "num"), new("cpu", "Prozessor", "percent"), new("used", "Arbeitsspeicher", "percent"), new("memory", "Speicher gesamt", "bytes", true), new("votes", "Zählt bei Abstimmungen"), Hide("stateKey"), Hide("self"), Hide("memoryUsed"), Tone]),
        new("roles", "Rollen", "Auf diesem Cluster läuft noch keine Rolle.",
            [new("title", "Rolle"), new("kind", "Art"), new("state", "Stand", "badge"), new("device", "Läuft auf", "device"), new("priority", "Priorität"), new("reason", "Meldung"), Hide("stateKey"), Hide("vm"), Hide("priorityKey"), Tone], ["state", "kind"]),
        new("disks", "Datenträger", "Der Cluster hat keine eigenen Datenträger.",
            [new("title", "Datenträger"), new("path", "Pfad", "sub"), new("kind", "Art"), new("used", "Belegt", "percent"), new("free", "Frei", "bytes"), new("size", "Größe", "bytes"), new("device", "Zuständig", "device"), new("state", "Stand", "badge"), new("reason", "Meldung", "", true), Hide("csv"), Tone], ["kind", "state"]),
        new("networks", "Netzwerke", "Der Cluster nennt keine Netzwerke.",
            [new("title", "Netzwerk"), new("address", "Netz", "mono"), new("use", "Wofür"), new("state", "Stand", "badge"), new("cards", "Netzwerkkarten", "lines"), Hide("roleKey"), Tone]),
        new("events", "Ereignisse", "In den letzten 14 Tagen gab es keine Warnungen und Fehler.",
            [new("title", "Zeitpunkt", "date"), new("level", "Stufe", "badge"), new("message", "Meldung", "raw"), new("event", "Ereignis", "num", true), Tone], ["level"]),
    ],
    [
        new("role.start", "Starten", I.Play, "roles") { When = "stateKey=Offline|Failed|PartialOnline", Quick = true, Later = true, Seconds = 230 },
        new("role.move", "Verschieben …", I.Move, "roles")
        {
            When = "stateKey=Online|PartialOnline|Offline|Failed", Quick = true, Long = true, Ok = "Verschieben", Seconds = 3600, Text = "Laufende VMs ziehen um, ohne dass sie anhalten. Alle anderen Rollen sind dabei kurz weg.",
            Fields = [new("node", "Wohin", "id", "Leer = der Cluster sucht sich den besten Knoten.", Rows: "nodes"), new("live", "Laufende VMs ohne Unterbrechung verschieben", "bool", "Aus = Bastion speichert die VM, verschiebt sie und startet sie wieder. Das geht schneller, sie ist aber kurz weg.", Default: "1")],
        },
        new("role.priority", "Priorität ändern …", I.Pen, "roles") { Ok = "Speichern", Later = true, Text = "Fällt ein Knoten aus, startet der Cluster die wichtigen Rollen zuerst.", Fields = [new("priority", "Priorität", "choice", Required: true, From: "priorityKey", Default: "2000", Choices: [C("3000", "Hoch"), C("2000", "Mittel"), C("1000", "Niedrig"), C("0", "Nicht von selbst starten")])] },
        new("role.stop", "Beenden …", I.Stop, "roles") { When = "stateKey=Online|PartialOnline", Danger = true, Ok = "Beenden", Seconds = 230, Text = "Virtuelle Computer fahren herunter. Alles andere ist sofort weg, bis du die Rolle wieder startest." },
        new("node.check", "Vorher prüfen", I.Glass, "nodes") { Query = true, Inner = true, Many = false, Columns = [new("title", "Prüfung"), new("value", "Ergebnis"), new("state", "Einschätzung", "badge"), Hide("key"), Tone] },
        new("node.drain", "Anhalten und leeren …", I.Pause, "nodes") { When = "stateKey=Up", Quick = true, Danger = true, Long = true, Many = false, Check = "node.check", Ok = "Anhalten und leeren", Seconds = 7200, Text = "Alle Rollen ziehen auf die anderen Knoten um. Danach kannst du diesen Knoten gefahrlos warten oder neu starten." },
        new("node.restart", "Leeren, neu starten und zurückholen …", I.Again, "nodes")
        {
            When = "stateKey=Up;self=1", Danger = true, Long = true, Many = false, Check = "node.check", Ok = "Leeren und neu starten", Seconds = 7200,
            Text = "Erst ziehen alle Rollen um, dann startet dieser Server neu. Sobald er wieder im Cluster ist, kommen seine Rollen zurück.", Warn = "Lässt sich eine Rolle nicht verschieben, bricht Bastion ab und startet nicht neu.",
        },
        new("node.resume", "Wieder aufnehmen …", I.Play, "nodes") { When = "stateKey=Paused", Quick = true, Many = false, Ok = "Aufnehmen", Seconds = 230, Text = "Der Knoten darf wieder Rollen übernehmen.", Fields = [new("back", "Seine Rollen gleich zurückholen", "bool", Default: "1")] },
        new("disk.move", "Zuständigen Knoten ändern …", I.Move, "disks") { Ok = "Ändern", Seconds = 230, Text = "Freigegebene Volumes bleiben dabei erreichbar. Andere Datenträger sind kurz weg.", Fields = [new("node", "Zuständig wird", "id", "Leer = der Cluster sucht sich den besten Knoten.", Rows: "nodes")] },
    ]) { Hours = 1 };

    /// <summary>Hyper-V-Replikation, Unterreiter im Bereich „Hyper-V“. Beide Server zeigen dieselbe VM, jeder von seiner Seite.</summary>
    public static readonly ServerService Replica = new("replica", "Hyper-V-Replikation", "Kopien von VMs auf einem anderen Server, Testfailover und Umschalten im Notfall.", [C("vmms", "Hyper-V-Verwaltung")],
    [
        new("vms", "Mit Kopie", "Keine VM wird auf einen anderen Server kopiert, und keine Kopie kommt hier an.",
            [new("title", "VM"), new("way", "Richtung"), new("device", "Anderer Server", "device"), new("state", "Stand", "badge"), new("last", "Zuletzt übertragen", "date"), new("every", "Abstand"), new("pending", "Noch zu übertragen", "bytes"), new("test", "Letzter Test", "date"), new("vm", "VM hier", "", true), new("points", "Frühere Stände", "num", true), new("reason", "Meldung", "", true), Hide("side"), Hide("partner"), Hide("stateKey"), Hide("frequency"), Hide("testing"), Tone], ["way", "state"]),
        new("free", "Ohne Kopie", "Für jede VM auf diesem Server ist die Replikation eingerichtet.",
            [new("title", "VM"), new("state", "Stand"), new("size", "Belegt", "bytes"), new("disks", "Festplatten", "num"), Locked]),
    ],
    [
        new("replica.test", "Testfailover …", I.Play, "vms")
        {
            Side = "replica", When = "stateKey=Replicating|Suspended|Error", Why = "Ein Test geht erst, wenn die Kopie vollständig ist.", Quick = true, Long = true, Many = false, Ok = "Test starten", Seconds = 3600,
            Text = "Auf dem Server mit der Kopie startet eine zweite Kopie der VM ohne Netzwerk. Die echte VM läuft weiter, die Replikation auch.",
            Fields = [new("clean", "Danach selbst aufräumen", "bool", "Bastion wartet, bis Windows in der Kopie antwortet, merkt sich das Ergebnis und löscht sie wieder.", Default: "1")],
        },
        new("replica.testend", "Test beenden und aufräumen …", I.Broom, "vms") { Side = "replica", When = "testing=1", Many = false, Ok = "Aufräumen", Seconds = 230, Text = "Löscht die Testkopie. Die echte VM und die Replikation bleiben unberührt." },
        new("replica.check", "Vorher prüfen", I.Glass, "vms") { Query = true, Inner = true, Many = false, Side = "both", Columns = [new("title", "Prüfung"), new("value", "Ergebnis"), new("state", "Einschätzung", "badge"), Hide("key"), Tone] },
        new("failover.planned", "Geplant umschalten …", I.Swap, "vms")
        {
            Side = "both", When = "stateKey=Replicating", Why = "Das geht nur, solange die Replikation läuft. Ist der andere Server ausgefallen, nimm „Im Notfall umschalten“.", Danger = true, Many = false, Check = "replica.check", Ok = "Umschalten", Seconds = 14400,
            Text = "Die VM fährt herunter, der Rest wird übertragen, dann startet sie auf dem anderen Server. Danach läuft die Replikation andersherum. Dabei geht nichts verloren.", Warn = "Bis die VM drüben läuft, ist sie nicht erreichbar.",
        },
        new("failover.prepare", "Herunterfahren und Rest übertragen", I.Stop, "vms") { Inner = true, Side = "primary", Long = true, Many = false, Seconds = 14400 },
        new("failover.finish", "Hier starten", I.Play, "vms") { Inner = true, Side = "replica", Long = true, Many = false, Seconds = 3600, Fields = [new("reverse", "Richtung umdrehen", "bool", Default: "1")] },
        new("failover.now", "Im Notfall umschalten …", I.Swap, "vms")
        {
            Side = "replica", When = "side=replica;stateKey=Replicating|Suspended|Error", Why = "Das geht nur an dem Server, auf dem die Kopie liegt, und nur bei einer vollständigen Kopie.", Danger = true, Many = false, Long = true, Ok = "Jetzt umschalten", Seconds = 3600,
            Text = "Nur, wenn der andere Server ausgefallen ist: Die Kopie startet sofort mit dem letzten übertragenen Stand. Alles, was danach dazukam, fehlt.", Warn = "Läuft die echte VM noch, gibt es sie danach zweimal im Netz. Bastion fragt den anderen Server vorher, wenn er erreichbar ist.",
        },
        new("failover.cancel", "Umschalten zurücknehmen …", I.Back, "vms") { When = "stateKey=PreparedForFailover|FailedOverWaitingCompletion|FailedOver", Danger = true, Many = false, Ok = "Zurücknehmen", Seconds = 230, Text = "Die VM gilt hier wieder als vorher. Was seit dem Umschalten in ihr geändert wurde, geht verloren." },
        new("failover.reverse", "Richtung umdrehen …", I.Move, "vms") { When = "side=replica;stateKey=FailedOverWaitingCompletion|FailedOver", Many = false, Ok = "Umdrehen", Seconds = 230, Text = "Die VM bleibt hier. Ab jetzt überträgt dieser Server ihre Änderungen auf den anderen. Dessen alten Stand überschreibt das." },
        new("replica.pause", "Anhalten", I.Pause, "vms") { When = "stateKey=Replicating|InitialReplicationInProgress|Resynchronizing", Later = true },
        new("replica.resume", "Fortsetzen", I.Play, "vms") { When = "stateKey=Suspended|Error|WaitingForStartResynchronize|ResynchronizeSuspended|ReadyForInitialReplication|WaitingForUpdateCompletion", Later = true, Seconds = 230, Text = "Ist ein voller Abgleich nötig, beginnt er gleich. Er vergleicht die ganzen Festplatten und bremst die VM so lange." },
        new("replica.edit", "Abstand ändern …", I.Pen, "vms") { Many = false, Side = "primary", Ok = "Speichern", Seconds = 230, Fields = [new("frequency", "Abstand", "choice", Required: true, From: "frequency", Default: "300", Choices: [C("30", "30 Sekunden"), C("300", "5 Minuten"), C("900", "15 Minuten")]), new("points", "Frühere Stände behalten", "int", "Je Stunde einer, 0 = nur den neuesten. Jeder kostet Platz auf dem anderen Server.", true, "0", From: "points", Max: 24)] },
        new("replica.remove", "Replikation entfernen …", I.Bin, "vms") { Danger = true, Ok = "Entfernen", Seconds = 230, Text = "Dieser Server überträgt oder empfängt danach nichts mehr. Die VM hier bleibt, wie sie ist.", Warn = "Auf dem anderen Server muss sie ebenfalls entfernt werden. Die Kopie dort löscht Bastion nicht." },
        new("replica.enable", "Replikation einrichten …", I.Plus, "free")
        {
            Quick = true, Ok = "Einrichten", Seconds = 230, Text = "Der andere Server muss Hyper-V haben und Kopien annehmen. Beide müssen in derselben Domäne oder in Domänen sein, die sich vertrauen.",
            Fields =
            [
                new("server", "Anderer Server", "host", "Voller Name, zum Beispiel srv-02.firma.example.", true), new("port", "Anschluss", "int", Required: true, Default: "80", Min: 1, Max: 65535),
                new("frequency", "Abstand", "choice", Required: true, Default: "300", Choices: [C("30", "30 Sekunden"), C("300", "5 Minuten"), C("900", "15 Minuten")]), new("points", "Frühere Stände behalten", "int", "Je Stunde einer, 0 = nur den neuesten.", true, "0", Max: 24),
                new("start", "Erste Übertragung", "choice", "Dabei geht die ganze VM über die Leitung.", true, "now", Choices: [C("now", "Sofort"), C("night", "In der nächsten Nacht um 22:00")]),
            ],
        },
        new("server.accept", "Kopien annehmen …", I.Lock)
        {
            Ok = "Speichern", Seconds = 230, Text = "Legt fest, ob andere Server ihre VMs hierher kopieren dürfen. Bastion öffnet dafür auch die Windows-Firewall.",
            Fields =
            [
                new("on", "Kopien von anderen Servern annehmen", "bool", Default: "1"), new("path", "Ordner für die Kopien", "path", Required: true, When: "on=1"), new("port", "Anschluss", "int", Required: true, Default: "80", Min: 1, Max: 65535, When: "on=1"),
                new("from", "Annehmen von", "host", "Leer = von jedem Server, der sich an der Domäne ausweisen kann. Oder ein Name wie srv-01.firma.example.", When: "on=1"),
            ],
        },
    ]);
}
