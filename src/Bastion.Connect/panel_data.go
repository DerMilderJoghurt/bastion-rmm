package main

import (
	"bufio"
	"encoding/json"
	"errors"
	"net"
	"sync"
	"time"
)

// Was der Agent dem Fenster liefert. Er entscheidet auch, was das Fenster darf: Hier wird nur angezeigt und gefragt.

type AgentState struct {
	Quit             bool       `json:"quit"`
	Program          string     `json:"program"`
	Sections         []string   `json:"sections"`
	CanInstall       bool       `json:"canInstall"`
	Company          string     `json:"company"`
	Color            string     `json:"color"`
	LogoID           string     `json:"logoId"`
	Version          string     `json:"version"`
	Host             string     `json:"host"`
	Title            string     `json:"title"` // Branding, leer = Bastion
	Subtitle         string     `json:"subtitle"`
	IconID           string     `json:"iconId"`
	Online           bool       `json:"online"`
	Inventory        *time.Time `json:"inventory"`
	InventoryRunning bool       `json:"inventoryRunning"`
	Shared           bool       `json:"shared"` // Terminalserver: Ein VPN gehört dort allen, das Fenster zeigt es nicht
	Updates          *struct {
		Scanned  *time.Time `json:"scanned"`
		Pending  int        `json:"pending"`
		Job      string     `json:"job"`
		Progress int        `json:"progress"`
		Error    string     `json:"error"`
		Reboot   bool       `json:"reboot"`
	} `json:"updates"`
	Remote []RemoteSession `json:"remote"`
	Unread int             `json:"unread"` // im Chat
	Pinned bool            `json:"pinned"` // Symbol immer in der Taskleiste
}

type RemoteSession struct {
	ID    string    `json:"id"`
	User  string    `json:"user"`
	Since time.Time `json:"since"`
}

type DeviceInfo struct {
	OS        string `json:"os"`
	OSVersion string `json:"osVersion"`
	Arch      string `json:"architecture"`
	CPU       string `json:"cpu"`
	Memory    int64  `json:"memory"`
	PublicIP  string `json:"publicIp"`
	Account   string `json:"account"`
	Details   struct {
		Manufacturer, Model, SerialNumber, Domain, OsBuild, OsDisplayVersion, TimeZone string
		BootTimeUtc                                                                    *time.Time
	} `json:"details"`
	Hardware struct {
		Firmware struct {
			CPU                                                                     string `json:"cpu"`
			LogicalCores, PhysicalCores                                             int
			BiosVendor, BiosVersion, BiosDate, BoardVendor, BoardModel, BoardSerial string
		} `json:"firmware"`
		Adapters []struct {
			Name, Description, Type, Mac string
			Up, Primary                  bool
			Addresses, Gateways, DNS     []string
			SpeedBps                     int64
		} `json:"adapters"`
		Memory []struct {
			Slot, Type, Manufacturer string
			CapacityBytes            int64
			SpeedMhz                 int
		} `json:"memory"`
		Gpus []struct {
			Name        string
			MemoryBytes int64
		} `json:"gpus"`
	} `json:"hardware"`
	Drives []struct {
		Name, Label, Kind     string
		TotalBytes, FreeBytes int64
	} `json:"drives"`
}

type Program struct {
	Name, Version, Publisher, Source string
}

type Update struct {
	Title, Kb, Category, Status string
	Date                        *time.Time
	Size                        int64
}

type UpdateLists struct {
	Source  string   `json:"source"`
	Pending []Update `json:"pending"`
	History []Update `json:"history"`
}

type actionResult struct {
	OK    bool   `json:"ok"`
	Error string `json:"error"`
}

// agentClient spricht mit dem Dienst, eine Zeile hin, eine zurück. Bricht die Verbindung ab, baut die nächste Frage sie neu auf.
type agentClient struct {
	dial func() (net.Conn, error)

	patience time.Duration // so lange darf eine Antwort dauern, 0 = 15 Sekunden

	mu   sync.Mutex
	conn net.Conn
	in   *bufio.Reader
}

func (c *agentClient) call(op, id string, out any) error { return c.send(op, id, "", out) }

func (c *agentClient) send(op, id, text string, out any) error {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.conn == nil {
		conn, err := c.dial()
		if err != nil {
			return err
		}
		c.conn, c.in = conn, bufio.NewReader(conn)
	}
	fail := func(err error) error {
		c.conn.Close()
		c.conn = nil
		return err
	}
	patience := c.patience
	if patience == 0 {
		patience = 15 * time.Second
	}
	_ = c.conn.SetDeadline(time.Now().Add(patience))
	request, _ := json.Marshal(struct {
		Op   string `json:"op"`
		ID   string `json:"id,omitempty"`
		Text string `json:"text,omitempty"`
	}{op, id, text})
	if _, err := c.conn.Write(append(request, '\n')); err != nil {
		return fail(err)
	}
	line, err := c.in.ReadBytes('\n')
	if err != nil {
		return fail(err)
	}
	return json.Unmarshal(line, out)
}

func (c *agentClient) act(op, id string) error {
	var r actionResult
	if err := c.call(op, id, &r); err != nil {
		return errors.New("offline")
	}
	if !r.OK {
		return errors.New(r.Error)
	}
	return nil
}
