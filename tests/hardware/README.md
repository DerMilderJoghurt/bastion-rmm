# Nachgestellte Fernwartungskarten

Antworten, wie sie iLO, iDRAC, iRMC, XClarity, IMM und Supermicro geben, nach den Handbüchern und MIBs der Hersteller nachgebaut. Alle Namen und Seriennummern sind erfunden.
Den Sensor „Serverhardware“ gibt es zweimal, in C# (`src/Bastion.Sensors.Hardware`) und in Go (`src/Bastion.Agent.Go/unix/bmc`). Beide lesen diese Dateien in ihren Tests und müssen
genau das melden, was in `expected.json` steht.

- `redfish-*.json`: Pfad und Antwort
- `snmp-*.txt`: Nummer, Art (`i` Zahl, `s` Text) und Wert
- `ribcl-ilo4.txt`: Übersicht, Antwort und Ablehnung, getrennt durch `=====`
- `ipmi.txt`: Funktion, Befehl und Daten, dahinter Code und Antwort

`expected.json` neu schreiben: `BASTION_WRITE_EXPECTED=1 dotnet test --filter HardwareSensorTests`, danach jede Änderung darin ansehen.
