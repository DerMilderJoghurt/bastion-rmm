//go:build unix

package bmc

import (
	"encoding/xml"
	"io"
	"net/http"
	"strings"
)

// Liest iLO 2 bis 4 über deren eigene XML-Schnittstelle (RIBCL). Sie kennt mehr als IPMI und braucht nichts, was erst eingeschaltet werden muss.
// Das Gegenstück steht in RibclReader.cs.

const (
	ribclAsk = "<?xml version=\"1.0\"?>\r\n<LOCFG version=\"2.21\"><RIBCL VERSION=\"2.0\"><LOGIN USER_LOGIN=\"{user}\" PASSWORD=\"{password}\"><SERVER_INFO MODE=\"read\">" +
		"<GET_EMBEDDED_HEALTH/><GET_HOST_POWER_STATUS/><GET_POWER_READINGS/></SERVER_INFO></LOGIN></RIBCL></LOCFG>\r\n"
	mostDepth = 100
)

// ribcl meldet nil, wenn dort kein iLO antwortet.
func (c *card) ribcl() (*machine, error) {
	// Diese Übersicht gibt es ohne Anmeldung.
	about, err := c.xml(http.MethodGet, "/xmldata?item=all", "")
	if err != nil && c.changed() {
		return nil, c.explain(err)
	}
	m := aboutIlo(documents(about))
	if m == nil {
		return nil, nil
	}
	safe := strings.NewReplacer("&", "&amp;", `"`, "&quot;", "<", "&lt;", ">", "&gt;")
	answer, err := c.xml(http.MethodPost, "/ribcl", strings.NewReplacer("{user}", safe.Replace(c.user), "{password}", safe.Replace(c.password)).Replace(ribclAsk))
	if err != nil {
		return nil, c.explain(err)
	}
	if err := fillIlo(m, documents(answer)); err != nil {
		return nil, err
	}
	m.certificate = c.seen
	return m, nil
}

func (c *card) xml(method, path, body string) (string, error) {
	response, data, err := c.send(c.ctx, ribclLimit, method, path, "text/xml; charset=utf-8", []byte(body))
	if err != nil || response.StatusCode != http.StatusOK {
		return "", err
	}
	return string(data), nil
}

// ---- XML ----

type node struct {
	name     string
	attrs    map[string]string
	text     string
	children []*node
}

// documents: iLO antwortet auf jeden Teil der Frage mit einem eigenen XML-Dokument, alle hintereinander.
func documents(text string) []*node {
	var list []*node
	for piece := range strings.SplitSeq(strings.ToValidUTF8(text, "\ufffd"), "<?xml") {
		if _, after, found := strings.Cut(piece, "?>"); found {
			piece = after
		}
		if n := document(piece); n != nil {
			list = append(list, n)
		}
	}
	return list
}

func document(text string) *node {
	reader := xml.NewDecoder(strings.NewReader(text))
	root := &node{}
	open := []*node{root}
	for {
		token, err := reader.Token()
		if err == io.EOF && len(root.children) > 0 {
			return root.children[0]
		}
		if err != nil || len(open) > mostDepth {
			return nil
		}
		last := open[len(open)-1]
		switch t := token.(type) {
		case xml.StartElement:
			n := &node{name: t.Name.Local, attrs: map[string]string{}}
			for _, a := range t.Attr {
				n.attrs[a.Name.Local] = a.Value
			}
			last.children = append(last.children, n)
			open = append(open, n)
		case xml.EndElement:
			open = open[:len(open)-1]
		case xml.CharData:
			last.text += string(t)
		}
	}
}

// under sind die direkten Kinder, leer = alle.
func (n *node) under(name string) []*node {
	var list []*node
	for _, c := range n.children {
		if name == "" || c.name == name {
			list = append(list, c)
		}
	}
	return list
}

// anywhere sind alle Nachkommen mit diesem Namen.
func (n *node) anywhere(name string) []*node {
	var list []*node
	for _, c := range n.children {
		if c.name == name {
			list = append(list, c)
		}
		list = append(list, c.anywhere(name)...)
	}
	return list
}

func (n *node) of(child string) string {
	if list := n.under(child); len(list) > 0 {
		return clean(list[0].attrs["VALUE"])
	}
	return ""
}

// ---- Auswertung ----

// aboutIlo nimmt Name und Seriennummer aus der Übersicht, nil = kein iLO.
func aboutIlo(answer []*node) *machine {
	for _, d := range answer {
		if d.name != "RIMP" {
			continue
		}
		find := func(name string) string {
			if list := d.anywhere(name); len(list) > 0 {
				return clean(list[0].text)
			}
			return ""
		}
		m := &machine{maker: "HPE", model: find("SPN"), serial: find("SBSN"), card: "iLO", firmware: find("FWRI"), way: "RIBCL"}
		if name := find("PN"); strings.Contains(name, "iLO") {
			m.card = strings.TrimRight(name[strings.Index(name, "iLO"):], ")")
		}
		return m
	}
	return nil
}

func fillIlo(m *machine, answer []*node) error {
	all := &node{children: answer}
	var health *node
	for _, d := range answer {
		for _, status := range d.under("RESPONSE") {
			code := strings.ToLower(status.attrs["STATUS"])
			if code == "0x005f" || code == "0x000a" || strings.Contains(strings.ToLower(status.attrs["MESSAGE"]), "login") {
				return cardError{text: "Die Karte lehnt die Anmeldung ab. Stimmen Benutzer und Kennwort?"}
			}
		}
		if data := d.under("GET_EMBEDDED_HEALTH_DATA"); health == nil && len(data) > 0 {
			health = data[0]
		}
	}
	if health == nil {
		return cardError{text: "Die Karte gibt den Zustand des Servers nicht heraus. Darf der Benutzer ihn lesen?"}
	}
	if power := all.anywhere("GET_HOST_POWER"); len(power) > 0 {
		m.off = power[0].attrs["HOST_POWER"] == "OFF"
	}
	if present := all.anywhere("PRESENT_POWER_READING"); len(present) > 0 {
		if watts := number(present[0].attrs["VALUE"]); watts != nil && *watts > 0 {
			m.watts = watts
		}
	}
	area := func(name string) (list []*node) {
		for _, a := range health.under(name) {
			list = append(list, a.children...)
		}
		return list
	}

	for _, f := range area("FANS") {
		l, here := word(f.of("STATUS"))
		if !here {
			continue
		}
		speed := number(f.of("SPEED"))
		if speed != nil {
			m.fanAt(*speed)
		}
		m.add(part{kind: kFan, name: f.of("LABEL"), level: l, state: when(speed != nil && *speed == 0 && l == bad, "steht"), value: with(speed, "%")})
	}
	for _, t := range area("TEMPERATURE") {
		l, here := word(t.of("STATUS"))
		celsius := number(t.of("CURRENTREADING"))
		if !here || celsius == nil || *celsius == 0 {
			continue
		}
		if m.inlet == nil && t.of("LOCATION") == "Ambient" {
			m.inlet = celsius
		}
		m.temperature(t.of("LABEL"), *celsius, l, show(*celsius)+" °C, zu heiß")
	}
	for _, p := range area("POWER_SUPPLIES") {
		if l, here := word(p.of("STATUS")); (p.name == "SUPPLY" || p.name == "POWER_SUPPLY") && p.of("PRESENT") != "No" && here {
			m.add(part{kind: kPower, name: p.of("LABEL"), level: l, state: when(l == bad, "ausgefallen")})
		}
	}
	for _, c := range area("PROCESSORS") {
		if l, here := word(c.of("STATUS")); here {
			m.add(part{kind: kProcessor, name: c.of("LABEL"), level: l, value: c.of("NAME")})
		}
	}
	for _, details := range area("MEMORY") {
		if details.name != "MEMORY_DETAILS" {
			continue
		}
		for _, d := range details.children {
			if l, here := word(d.of("STATUS")); here {
				size := number(d.of("SIZE"))
				if size != nil {
					size = new(*size / 1024)
				}
				m.add(part{kind: kMemory, name: strings.ReplaceAll(d.name, "_", " ") + " DIMM " + d.of("SOCKET"), level: l, value: with(size, "GB")})
			}
		}
	}
	for _, c := range area("STORAGE") {
		if c.name != "CONTROLLER" {
			continue
		}
		if l, here := word(either(c.of("CONTROLLER_STATUS"), c.of("STATUS"))); here {
			m.add(part{kind: kController, name: c.of("LABEL"), level: l})
		}
		for _, v := range c.anywhere("LOGICAL_DRIVE") {
			if l, here := word(v.of("STATUS")); here {
				state := "nicht vollständig"
				if l == bad {
					state = "ausgefallen"
				}
				m.add(part{kind: kVolume, name: v.of("LABEL"), level: l, state: state, value: v.of("FAULT_TOLERANCE")})
			}
		}
		for _, d := range c.anywhere("PHYSICAL_DRIVE") {
			if l, here := word(d.of("STATUS")); here {
				m.add(part{kind: kDrive, name: either(d.of("LABEL"), d.of("LOCATION")), level: l, state: when(l == bad, "ausgefallen"), value: either(d.of("CAPACITY"), d.of("MARKETING_CAPACITY")), serial: d.of("SERIAL_NUMBER")})
			}
		}
	}
	// Eine Zeile je Bereich, bei manchen steht der Zustand und die Redundanz in zwei Zeilen.
	kinds := map[string]string{"FANS": kFan, "TEMPERATURE": kTemperature, "POWER_SUPPLIES": kPower, "PROCESSOR": kProcessor, "MEMORY": kMemory, "STORAGE": kController, "BATTERY": kBattery}
	names := map[string]string{"NETWORK": "Netzwerkkarten", "BIOS_HARDWARE": "BIOS oder Hardware"}
	for _, g := range area("HEALTH_AT_A_GLANCE") {
		kind, name := kinds[g.name], ""
		if kind == "" {
			kind, name = kOther, either(names[g.name], g.name)
		}
		if l, here := word(g.attrs["STATUS"]); here {
			m.sum(kind, name, l, "")
		}
		if l, _ := word(g.attrs["REDUNDANCY"]); l > fine {
			switch kind {
			case kFan:
				m.sum(kFanSpare, "", warn, "verloren")
			case kPower:
				m.sum(kPowerSpare, "", warn, "verloren")
			}
		}
	}
	return nil
}
