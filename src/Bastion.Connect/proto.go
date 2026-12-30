package main

import "encoding/json"

// Rahmen zwischen Bastion Connect und Agent: Typ (1 Byte), Nummer (u32, Little Endian), Nutzdaten.
// Gegenstück: src/Bastion.Shared/Contracts/RemoteNetProtocol.cs.
const (
	frameOpen         = 0xA0
	frameClientData   = 0xA1
	frameClientEOF    = 0xA2
	frameClientClose  = 0xA3
	frameClientWindow = 0xA4
	framePing         = 0xA5
	frameState        = 0xAF

	frameHello       = 0xB0
	frameOpened      = 0xB1
	frameAgentData   = 0xB2
	frameAgentEOF    = 0xB3
	frameAgentClose  = 0xB4
	frameAgentWindow = 0xB5
	framePong        = 0xB6

	frameConfig = 0xC0
	frameNames  = 0xC1

	protoTCP = 6
	protoUDP = 17

	chunkSize  = 32 * 1024
	windowSize = 1024 * 1024
)

// Config ist der Auftrag des Servers.
type Config struct {
	Mode     string `json:"mode"`
	Device   string `json:"device"`
	DeviceID string `json:"deviceId"`
	Port     int    `json:"port"`
	User     string `json:"user"`
	// Gespeicherter Zugang für Remotedesktop (ab Server 0.113.0).
	Domain   string `json:"domain"`
	Password string `json:"password"`
	// Eigene Namen der Geräte beim Kunden: Zone, darin je Gerät seine Adressen (ab Server 0.65.0).
	Zone  string              `json:"zone"`
	Names map[string][]string `json:"names"`
	// Namen erst einmal nicht umleiten. Mit frameNames schaltet der Server es im laufenden VPN um.
	NamesOff bool `json:"namesOff"`
}

// Hello schickt der Agent, sobald er bereit ist.
type Hello struct {
	Address  string   `json:"address"`
	Networks []string `json:"networks"`
	DNS      []string `json:"dns"`     // am Gerät eingetragene DNS-Server (ab Agent 0.61.2)
	Domains  []string `json:"domains"` // Domänen, die er kennt
}

// Route nennt ein Netz hinter dem Agent und unter welchen Adressen dieser PC es erreicht.
type Route struct {
	Remote string `json:"remote"`
	Local  string `json:"local"`
}

// State ist der Stand für die Webseite.
type State struct {
	State   string   `json:"state"`
	Message string   `json:"message,omitempty"`
	Address string   `json:"address,omitempty"`
	Routes  []Route  `json:"routes,omitempty"`
	Skipped []string `json:"skipped,omitempty"`
	Domains []string `json:"domains,omitempty"` // Namen darunter gehen durch das VPN
}

func toJSON(v any) []byte {
	b, _ := json.Marshal(v)
	return b
}
