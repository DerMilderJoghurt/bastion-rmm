package main

import (
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
)

// Die Nachrichten an den Server, Feld für Feld wie in src/Bastion.Shared/Contracts/Dtos.cs. Listen, die dort nicht fehlen dürfen, sind nie nil.

type inventory struct {
	Hostname          string            `json:"hostname"`
	OsPlatform        string            `json:"osPlatform"`
	OsDescription     string            `json:"osDescription"`
	OsVersion         string            `json:"osVersion"`
	Architecture      string            `json:"architecture"`
	CPUModel          string            `json:"cpuModel"`
	CPUCores          int               `json:"cpuCores"`
	TotalMemoryBytes  int64             `json:"totalMemoryBytes"`
	AgentVersion      string            `json:"agentVersion"`
	RuntimeIdentifier string            `json:"runtimeIdentifier"`
	Details           *systemDetails    `json:"details,omitempty"`
	Drives            []drive           `json:"drives,omitempty"`
	Network           []networkAdapter  `json:"network,omitempty"`
	Health            *health           `json:"health,omitempty"`
	Software          []software        `json:"software,omitempty"`
	Services          []service         `json:"services,omitempty"`
	Hardware          *hardware         `json:"hardware,omitempty"`
	Users             *localUsers       `json:"users,omitempty"`
	Snapshots         map[string]string `json:"snapshots,omitempty"`
	SnapshotErrors    map[string]string `json:"snapshotErrors,omitempty"`
	Sync              *inventorySync    `json:"sync,omitempty"`
	Incomplete        []string          `json:"incomplete,omitempty"`
	// Neu gegenüber dem .NET-Agent, ein älterer Server übergeht es.
	Small *smallAgent `json:"small,omitempty"`

	extra       map[string]feature.Section // angemeldete Felder, siehe Paket feature
	extraValues map[string]any
	extraHealth map[string]any
}

// smallAgent sagt dem Server, was dieser Agent kann, damit er nur das anbietet.
type smallAgent struct {
	System   string   `json:"system"`  // opnsense, pfsense, openwrt, synology …
	Service  string   `json:"service"` // Dienstverwaltung: systemd, openrc, procd, freebsd …
	Actions  []string `json:"actions"`
	Channels []string `json:"channels"`
}

type inventorySync struct {
	Sums   map[string]string `json:"sums"`
	Reason string            `json:"reason"`
}

type systemDetails struct {
	Manufacturer     *string    `json:"manufacturer"`
	Model            *string    `json:"model"`
	SerialNumber     *string    `json:"serialNumber"`
	Domain           *string    `json:"domain"`
	DeviceType       string     `json:"deviceType"`
	LastUser         *string    `json:"lastUser"`
	BootTimeUtc      *time.Time `json:"bootTimeUtc"`
	OsBuild          *string    `json:"osBuild"`
	OsDisplayVersion *string    `json:"osDisplayVersion"`
	TimeZone         *string    `json:"timeZone"`
	IsLaptop         *bool      `json:"isLaptop"`
	Virtualization   *string    `json:"virtualization,omitempty"` // Art aus VirtualKinds.cs
}

type drive struct {
	Name       string  `json:"name"`
	Label      *string `json:"label"`
	Format     *string `json:"format"`
	TotalBytes int64   `json:"totalBytes"`
	FreeBytes  int64   `json:"freeBytes"`
	IsSystem   bool    `json:"isSystem"`
	Ssd        bool    `json:"ssd"`
	Kind       *string `json:"kind"`
}

type networkAdapter struct {
	Name string   `json:"name"`
	Mac  string   `json:"mac"`
	IPv4 []string `json:"iPv4"`
	Up   bool     `json:"up"`
}

type health struct {
	RebootPending  *bool          `json:"rebootPending"`
	RebootReasons  []string       `json:"rebootReasons,omitempty"`
	Problems       []logs.Problem `json:"problems"`
	Server         *bool          `json:"server"` // nur Windows Server
	Desktop        bool           `json:"desktop"`
	Docker         *bool          `json:"docker,omitempty"`
	OsUpdates      *int           `json:"osUpdates,omitempty"`
	OsUpdateList   []update       `json:"osUpdateList,omitempty"`
	FailedServices []string       `json:"failedServices,omitempty"`
}

type software struct {
	ID           string  `json:"id"`
	Name         string  `json:"name"`
	Version      *string `json:"version"`
	Publisher    *string `json:"publisher"`
	Location     *string `json:"location"`
	Source       string  `json:"source"`
	Scope        string  `json:"scope"`
	User         *string `json:"user"`
	Installed    *string `json:"installed"` // JJJJ-MM-TT
	SizeBytes    *int64  `json:"sizeBytes"`
	CanUninstall bool    `json:"canUninstall"`
	// FromSource ist das Quellpaket. Alpine führt Schwachstellen darunter.
	FromSource *string `json:"fromSource,omitempty"`
}

type service struct {
	Name        string  `json:"name"`
	DisplayName string  `json:"displayName"`
	Status      string  `json:"status"`    // running, stopped, starting, stopping, failed, unknown
	StartType   string  `json:"startType"` // auto, manual, disabled
	Pid         int     `json:"pid"`
	Description *string `json:"description"`
	Own         *bool   `json:"own,omitempty"`
}

type hardware struct {
	Firmware *firmware `json:"firmware"`
	Adapters []nic     `json:"adapters"`
}

type firmware struct {
	CPU           *string `json:"cpu"`
	LogicalCores  int     `json:"logicalCores"`
	PhysicalCores int     `json:"physicalCores"`
	Sockets       int     `json:"sockets"`
	Architecture  *string `json:"architecture"`
	BiosVendor    *string `json:"biosVendor"`
	BiosVersion   *string `json:"biosVersion"`
	BiosDate      *string `json:"biosDate"`
	BoardVendor   *string `json:"boardVendor"`
	BoardModel    *string `json:"boardModel"`
	BoardSerial   *string `json:"boardSerial"`
	ChassisType   *int    `json:"chassisType"`
	MachineID     *string `json:"machineId"`
}

type nic struct {
	Name        string   `json:"name"`
	Description *string  `json:"description"`
	Type        string   `json:"type"`
	Up          bool     `json:"up"`
	Mac         *string  `json:"mac"`
	Addresses   []string `json:"addresses"`
	Prefixes    []int    `json:"prefixes"`
	Gateways    []string `json:"gateways"`
	DNS         []string `json:"dns"`
	SpeedBps    int64    `json:"speedBps"`
	Dhcp        *bool    `json:"dhcp"`
	Metric      *int     `json:"metric"`
	Primary     bool     `json:"primary"`
}

type localUsers struct {
	Mode   string      `json:"mode"`
	Domain *string     `json:"domain"`
	Users  []localUser `json:"users"`
}

type localUser struct {
	Name            string     `json:"name"`
	FullName        *string    `json:"fullName"`
	Enabled         bool       `json:"enabled"`
	Admin           bool       `json:"admin"`
	BuiltIn         bool       `json:"builtIn"`
	PasswordChanged *time.Time `json:"passwordChanged"`
	LastLogon       *time.Time `json:"lastLogon"`
	Description     *string    `json:"description"`
	Locked          bool       `json:"locked"`
	NeverExpires    bool       `json:"neverExpires"`
}

type update struct {
	ID             string     `json:"id"`
	Title          string     `json:"title"`
	Kb             *string    `json:"kb"`
	Category       *string    `json:"category"`
	Severity       *string    `json:"severity"`
	SizeBytes      *int64     `json:"sizeBytes"`
	Status         string     `json:"status"`
	Date           *time.Time `json:"date"`
	RebootRequired bool       `json:"rebootRequired"`
	Source         *string    `json:"source"`
	CurrentVersion *string    `json:"currentVersion"`
	NewVersion     *string    `json:"newVersion"`
}

type updateState struct {
	ScannedUtc    *time.Time `json:"scannedUtc"`
	Source        *string    `json:"source"`
	Available     []update   `json:"available"`
	History       []update   `json:"history"`
	Job           *string    `json:"job"`
	Progress      int        `json:"progress"`
	JobMessage    *string    `json:"jobMessage"`
	LastError     *string    `json:"lastError"`
	RebootPending bool       `json:"rebootPending"`
	Supported     bool       `json:"supported"`
}

type route struct {
	Target    string  `json:"target"`
	Gateway   *string `json:"gateway"`
	Interface *string `json:"interface"`
	Metric    *int    `json:"metric"`
}

type hostEntry struct {
	Address string `json:"address"`
	Names   string `json:"names"`
}

type systemNetwork struct {
	DNS      []string    `json:"dns"`
	Suffixes []string    `json:"suffixes"`
	Proxy    *string     `json:"proxy"`
	Routes   []route     `json:"routes"`
	Hosts    []hostEntry `json:"hosts"`
}

type openPort struct {
	Protocol string  `json:"protocol"`
	Port     int     `json:"port"`
	Address  string  `json:"address"`
	Local    bool    `json:"local"`
	Process  *string `json:"process"`
}

type fact struct {
	Name  string  `json:"name"`
	Value string  `json:"value"`
	Level *string `json:"level"`
}

type certificate struct {
	Subject    string    `json:"subject"`
	Issuer     string    `json:"issuer"`
	From       time.Time `json:"from"`
	To         time.Time `json:"to"`
	Thumbprint string    `json:"thumbprint"`
	Store      string    `json:"store"`
	HasKey     *bool     `json:"hasKey"`
	Names      *string   `json:"names"`
}

type systemLoad struct {
	CPU         float64 `json:"cpu"`
	MemoryUsed  int64   `json:"memoryUsed"`
	MemoryTotal int64   `json:"memoryTotal"`
	DiskRead    int64   `json:"diskRead"`
	DiskWrite   int64   `json:"diskWrite"`
	NetReceive  int64   `json:"netReceive"`
	NetSend     int64   `json:"netSend"`
}

type process struct {
	Pid     int     `json:"pid"`
	Name    string  `json:"name"`
	CPU     float64 `json:"cpu"`
	Memory  int64   `json:"memory"`
	User    *string `json:"user"`
	Session int     `json:"session"`
}

type processSnapshot struct {
	Load      systemLoad `json:"load"`
	Processes []process  `json:"processes"`
	Total     int        `json:"total"`
}

type serverInfo struct {
	ServerVersion    string `json:"serverVersion"`
	UpdatePublicKey  string `json:"updatePublicKey"`
	InventoryMinutes *int   `json:"inventoryMinutes"`
	InventorySync    bool   `json:"inventorySync"`
	UninstallReports bool   `json:"uninstallReports"`

	Addresses []string `json:"addresses"`
}

type channelRequest struct {
	SessionID   string  `json:"sessionId"`
	Kind        string  `json:"kind"`
	RequestedBy string  `json:"requestedBy"`
	Option      *string `json:"option"`
}

type updateOffer struct {
	Version           string `json:"version"`
	RuntimeIdentifier string `json:"runtimeIdentifier"`
	Sha256            string `json:"sha256"`
	SizeBytes         int64  `json:"sizeBytes"`
	Signature         string `json:"signature"`
	Now               bool   `json:"now"`
}

type updateReport struct {
	Version string  `json:"version"`
	Stage   string  `json:"stage"`
	Message *string `json:"message"`
}
