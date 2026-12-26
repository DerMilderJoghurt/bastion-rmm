//go:build unix

package bmc

import (
	"fmt"
	"math"
	"slices"
	"strings"
)

// redfish geht durch die Seiten einer Karte und sammelt, was über die Hardware dort steht. Die Hersteller setzen den Standard verschieden um, deshalb
// darf überall etwas fehlen. Das Gegenstück steht in RedfishReader.cs.
type redfish struct {
	get    func(path string) (status int, body page, err error)
	m      machine
	seen   map[string]bool
	expand string
	failed error // die Karte lehnt die Anmeldung ab
}

const (
	mostSystems = 4
	mostChassis = 8
	mostMembers = 200
	mostPages   = 5
	mostSingle  = 24
)

// So heißen die Protokolle mit den Hardwarefehlern, das beste zuerst.
var logNames = []string{"IML", "Sel", "SEL", "SystemEventLog", "PlatformLog", "StandardLog", "Log1"}

// ---- Seiten ----

func (r *redfish) fetch(path string) (int, page) {
	if r.failed != nil {
		return 0, page{}
	}
	status, body, err := r.get(path)
	if err != nil {
		r.failed = err
	}
	return status, body
}

// page ist eine Seite, leer = gibt es nicht. Ging es nur nicht, steht der Bereich danach unter „nicht lesbar“.
func (r *redfish) page(path, area string) page {
	if path == "" {
		return page{}
	}
	status, body := r.fetch(path)
	if body.v == nil && !slices.Contains([]int{400, 404, 405, 501}, status) {
		r.m.missed = append(r.m.missed, area)
	}
	return body
}

func (r *redfish) expanded(path, area string) page {
	var p page
	if r.expand != "" {
		_, p = r.fetch(path + r.expand)
	}
	if !p.object() {
		p = r.page(path, area)
	}
	return p
}

// members sind alle Einträge einer Liste. Wo die Karte es kann, kommen sie in einem Stück, sonst einzeln.
func (r *redfish) members(path, area string, most int) []page { return r.some(path, area, most, false) }

// some liest bei whole nur, was am Stück kommt. Einzelne Seiten fragt Bastion dann nicht ab.
func (r *redfish) some(path, area string, most int, whole bool) []page {
	if path == "" {
		return nil
	}
	var list []page
	p := r.expanded(path, area)
	for i := 1; p.object() && len(list) < most; i++ {
		for _, member := range entries(p) {
			if len(list) >= most {
				break
			}
			if member.fields() <= 1 && whole {
				continue
			} else if member.fields() <= 1 {
				member = r.page(member.link(), area)
			}
			if member.object() {
				list = append(list, member)
			}
		}
		next := either(p.link("Members@odata.nextLink"), following(p))
		if next == "" || i >= mostPages {
			break
		}
		p = r.page(next, area)
	}
	return list
}

func following(p page) string {
	return local(either(p.str("Members@odata.nextLink"), p.str("@odata.nextLink")))
}

func entries(p page) []page {
	if list := append(p.objects("Members"), p.objects("Items")...); len(list) > 0 {
		return list
	}
	return p.objects("links", "Member")
}

func (r *redfish) linked(links []page, area string) []page {
	var list []page
	for _, l := range links[:min(len(links), mostMembers)] {
		path := l.link()
		if key := strings.ToLower(strings.TrimRight(path, "/")); path == "" || r.seen[key] {
			continue
		} else {
			r.seen[key] = true
		}
		if p := r.page(path, area); p.object() {
			list = append(list, p)
		}
	}
	return list
}

// ---- Zustand ----

func rollup(p page) string {
	return either(p.str("Status", "HealthRollup"), p.str("Status", "HealthRollUp"))
}

// health meldet false, wenn das Bauteil fehlt oder abgeschaltet ist.
func health(p page) (level, bool) {
	l := rate(either(p.str("Status", "Health"), rollup(p)))
	switch p.str("Status", "State") {
	case "Absent":
		return fine, false
	case "Disabled", "Deferring":
		return l, l != fine
	case "UnavailableOffline":
		return bad, true
	case "Degraded":
		return max(l, warn), true
	}
	return l, true
}

func rate(health string) level {
	switch strings.ToUpper(health) {
	case "WARNING", "DEGRADED":
		return warn
	case "CRITICAL", "FAILED":
		return bad
	}
	return fine
}

// numbered: „PSU“ sagt bei zwei Netzteilen nicht, welches. Namen ohne Nummer bekommen deshalb eine.
func numbered(name string, index, count int) string {
	switch {
	case name == "":
		return fmt.Sprint(index + 1)
	case count > 1 && !strings.ContainsAny(name, "0123456789"):
		return fmt.Sprintf("%s %d", name, index+1)
	}
	return name
}

// ---- Alles ----

func (r *redfish) read(root page) (*machine, error) {
	r.seen = map[string]bool{}
	if can := root.at("ProtocolFeaturesSupported", "ExpandQuery"); can.yes("NoLinks") {
		r.expand = "?$expand=.($levels=1)"
	} else if can.yes("ExpandAll") {
		r.expand = "?$expand=*($levels=1)"
	}
	systems := r.members(either(root.link("Systems"), "/redfish/v1/Systems"), "Server", mostSystems)
	switch {
	case r.failed != nil:
		return nil, r.failed
	case len(systems) == 0 && len(r.m.missed) > 0:
		return nil, cardError{text: "Die Karte gibt den Zustand des Servers nicht heraus. Darf der Benutzer ihn lesen?"}
	case len(systems) == 0:
		return nil, cardError{text: "Die Karte nennt keinen Server"}
	}
	managers := r.members(either(root.link("Managers"), "/redfish/v1/Managers"), "Fernwartungskarte", mostSystems)
	var manager page
	if len(managers) > 0 {
		manager = managers[0]
	}
	r.card(root, systems[0], manager)

	var chassis []page
	for _, s := range systems {
		r.m.off = r.m.off || s.str("PowerState") == "Off" || s.str("PowerState") == "PoweringOff"
		r.m.health = max(r.m.health, rate(s.str("Status", "Health")), rate(rollup(s)))
		chassis = append(chassis, r.linked(s.list("Links", "Chassis"), "Gehäuse")...)
		r.storage(s)
		r.pieces(s, "Memory", "MemorySummary", kMemory, "Arbeitsspeicher")
		r.pieces(s, "Processors", "ProcessorSummary", kProcessor, "Prozessoren")
	}
	if len(chassis) == 0 {
		chassis = r.members(either(root.link("Chassis"), "/redfish/v1/Chassis"), "Gehäuse", mostChassis)
	}
	for _, c := range chassis[:min(len(chassis), mostChassis)] {
		r.chassis(c)
	}
	for _, s := range systems {
		r.summary(s)
	}
	r.log(append(systems, managers...))
	return &r.m, r.failed
}

func (r *redfish) card(root, system, manager page) {
	m := &r.m
	m.maker = either(system.str("Manufacturer"), root.str("Vendor"))
	m.model, m.bios, m.firmware = system.str("Model"), system.str("BiosVersion"), manager.str("FirmwareVersion")
	m.serial = system.str("SerialNumber")
	if tag := system.str("SKU"); tag != "" && startsWith(m.maker, "Dell") {
		m.serial = tag
	}
	m.clock = manager.time("DateTime")
	m.card = cardOf(m.maker)
	if model := manager.str("Model"); startsWith(model, "iLO") || startsWith(model, "iRMC") || strings.Contains(strings.ToLower(model), "xclarity") {
		m.card = model
	}
	// iLO schreibt den Namen noch einmal in die Version: „iLO 5 v2.78“.
	if startsWith(m.firmware, m.card) {
		m.firmware = strings.TrimSpace(m.firmware[len(m.card):])
	}
}

// oem sind die eigenen Angaben von HPE, bei iLO 4 heißt der Hersteller dort noch „Hp“.
func oem(p page, path ...string) page {
	if own := p.at("Oem", "Hpe").at(path...); own.object() {
		return own
	}
	return p.at("Oem", "Hp").at(path...)
}

// summary nimmt die Sammelmeldungen, wenn kein einzelnes Bauteil auffiel.
func (r *redfish) summary(system page) {
	hpe := oem(system, "AggregateHealthStatus")
	for _, s := range [][3]string{
		{kFan, "Fans"}, {kPower, "PowerSupplies"}, {kTemperature, "Temperatures"}, {kMemory, "Memory"}, {kProcessor, "Processors"}, {kController, "Storage"},
		{kBattery, "SmartStorageBattery", "des RAID-Controllers"}, {kOther, "BiosOrHardwareHealth", "BIOS oder Hardware"}, {kOther, "Network", "Netzwerkkarten"},
	} {
		r.m.sum(s[0], s[2], rate(hpe.str(s[1], "Status", "Health")), "")
	}
	for _, s := range [][2]string{{kFanSpare, "FanRedundancy"}, {kPowerSpare, "PowerSupplyRedundancy"}} {
		// „NonRedundant“ heißt nur, dass es nie ein zweites gab.
		if slices.Contains([]string{"FailedRedundant", "Failed", "Degraded"}, hpe.str(s[1])) {
			r.m.sum(s[0], "", warn, "verloren")
		}
	}
}

// ---- Arbeitsspeicher und Prozessoren ----

// pieces sind die einzelnen Riegel und Prozessoren, wenn die Karte sie am Stück liefert. Sonst wären es bei manchen Servern 48 Seiten, die fragt Bastion nur ab,
// wenn die Zusammenfassung fehlt oder etwas meldet.
func (r *redfish) pieces(system page, field, summary, kind, area string) {
	total := system.at(summary)
	known := either(rollup(total), total.str("Status", "Health"))
	value := total.str("Model")
	if kind == kMemory {
		value = with(total.num("TotalSystemMemoryGiB"), "GB")
	}
	good := known != "" && rate(known) == fine
	start := len(r.m.parts)
	if !good || r.expand != "" {
		for _, p := range r.some(system.link(field), area, mostMembers, good) {
			l, here := health(p)
			size := p.num("CapacityMiB")
			// Leere Steckplätze stehen bei iLO 4 als „NotPresent“ in der Liste.
			if slot := p.str("DIMMStatus"); !here || slot == "NotPresent" || slot == "Unknown" || kind == kMemory && size != nil && *size == 0 {
				continue
			}
			about, note := p.str("Model"), ""
			if kind == kMemory {
				about = ""
				if mib := first(size, p.num("SizeMB")); mib != nil {
					about = show(*mib/1024) + " GB"
				}
				if number := p.str("PartNumber"); number != "" {
					note = joined(" ", p.str("Manufacturer"), number)
				}
			}
			own := p.str("Oem", "Hpe", "DIMMStatus")
			r.m.add(part{kind: kind, name: either(p.str("DeviceLocator"), p.str("SocketLocator"), p.str("Socket"), p.str("Name"), p.str("Id")), level: l,
				state: when(own == "Degraded" || own == "DegradedError", "Fehler gemeldet"), value: about, note: note})
		}
	}
	if len(r.m.parts) == start && total.object() {
		r.m.add(part{kind: kind, value: value})
	}
	r.m.sum(kind, "", rate(known), "")
}

// ---- Laufwerke ----

func (r *redfish) storage(system page) {
	const area = "Laufwerke"
	start := len(r.m.parts)
	all := func(path string) []page { return r.members(path, area, mostMembers) }
	found := all(system.link("Storage"))
	for _, s := range found {
		controllers := s.objects("StorageControllers")
		if more := s.link("Controllers"); len(controllers) == 0 && more != "" {
			controllers = all(more)
		}
		for _, c := range controllers {
			if l, here := health(c); here {
				name, model := c.str("Name"), c.str("Model")
				r.m.add(part{kind: kController, name: either(name, model, s.str("Name")), level: l, note: when(name != "" && model != name, model)})
			}
		}
		for _, d := range r.linked(s.list("Drives"), area) {
			r.drive(d)
		}
		for _, v := range all(s.link("Volumes")) {
			if p, here := volume(v); here {
				r.m.add(p)
			}
		}
		if l, here := health(s); here && len(controllers) == 0 {
			r.m.sum(kController, s.str("Name"), l, "")
		}
	}
	if len(found) == 0 {
		for _, simple := range all(system.link("SimpleStorage")) {
			for _, d := range simple.list("Devices") {
				if l, here := health(d); here {
					r.m.add(part{kind: kDrive, name: d.str("Name"), level: l, value: d.str("Model")})
				}
			}
		}
	}
	r.smart(system, start, area)
	r.drives(start)
}

// smart liest Smart-Array-Controller. iLO 4 und 5 führen sie an eigener Stelle, iLO 5 manche zusätzlich auch wie alle anderen.
// Ab start stehen in der Liste die Bauteile dieses Servers.
func (r *redfish) smart(system page, start int, area string) {
	own := either(system.link("Oem", "Hpe", "Links", "SmartStorage"), system.link("Oem", "Hp", "Links", "SmartStorage"), system.link("Oem", "Hp", "links", "SmartStorage"))
	if own == "" {
		return
	}
	// Was schon in der Liste steht. Jedes davon passt nur einmal.
	var open []int
	for i := start; i < len(r.m.parts); i++ {
		open = append(open, i)
	}
	join := func(p part, same func(part) bool) {
		p = p.tidy()
		at := slices.IndexFunc(open, func(i int) bool { return r.m.parts[i].kind == p.kind && same(r.m.parts[i]) })
		if at < 0 {
			r.m.add(p)
			return
		}
		known := &r.m.parts[open[at]]
		open = slices.Delete(open, at, at+1)
		*known = known.worse(p)
		known.serial = either(known.serial, p.serial)
	}
	all := func(path string) []page { return r.members(path, area, mostMembers) }
	pages := r.page(own, area)
	for _, array := range all(either(pages.link("Links", "ArrayControllers"), pages.link("links", "ArrayControllers"))) {
		model, name := array.str("Model"), array.str("Name")
		if l, here := health(array); here {
			mine := func(text string) bool { return text != "" && (core(text) == core(model) || core(text) == core(name)) }
			join(part{kind: kController, name: either(model, name), level: l, serial: array.str("SerialNumber")}, func(o part) bool { return mine(o.name) || mine(o.note) })
		}
		for _, d := range all(either(array.link("Links", "PhysicalDrives"), array.link("links", "PhysicalDrives"))) {
			r.drive(d)
		}
		// Beide Stellen benennen denselben Verbund nicht immer gleich, dann verraten ihn Art und Größe.
		for _, v := range all(either(array.link("Links", "LogicalDrives"), array.link("links", "LogicalDrives"))) {
			p, here := volume(v)
			if !here {
				continue
			}
			named := func(o part) bool { return core(o.name) == core(p.name) }
			alike := func(o part) bool {
				return o.size != nil && p.size != nil && *o.size > 0 && math.Abs(*o.size-*p.size) < *o.size*.02 && o.value == p.value
			}
			if slices.ContainsFunc(open, func(i int) bool { return r.m.parts[i].kind == kVolume && named(r.m.parts[i]) }) {
				join(p, named)
			} else {
				join(p, alike)
			}
		}
	}
}

func (r *redfish) drive(d page) {
	l, here := health(d)
	if !here {
		return
	}
	soon := d.yes("FailurePredicted") || slices.ContainsFunc(d.list("DiskDriveStatusReasons"), func(p page) bool { return strings.Contains(strings.ToLower(p.str()), "predictive") })
	state := when(l == bad, "ausgefallen")
	if soon {
		l, state = max(l, warn), "Ausfall angekündigt"
	}
	// So stuft HPE den Verschleiß ein.
	wear := either(d.str("Oem", "Hpe", "WearStatus"), d.str("WearStatus"))
	worn, why := fine, ""
	switch wear {
	case "SSDWearOut":
		worn, why = bad, "verschlissen"
	case "TwoPercentThreshold":
		worn, why = bad, "Restlebensdauer unter 2 %"
	case "FivePercentThreshold":
		worn, why = warn, "Restlebensdauer unter 5 %"
	case "FiftySixDayThreshold":
		worn, why = warn, "in weniger als 56 Tagen verschlissen"
	}
	if worn > l {
		l, state = worn, why
	}
	// HPE nennt auch, wie viel verbraucht ist, alle anderen nur, was noch bleibt.
	life, used := d.num("PredictedMediaLifeLeftPercent"), d.num("SSDEnduranceUtilizationPercentage")
	if (life == nil || *life == 0) && used != nil {
		life = new(max(0, 100-*used))
	}
	if either(d.str("MediaType"), "SSD") != "SSD" {
		life = nil
	}
	place := d.str("Location")
	if list := d.list("Location"); place == "" && len(list) > 0 {
		place = list[0].str("Info")
	}
	place = either(place, d.str("PhysicalLocation", "PartLocation", "ServiceLabel"), d.str("PhysicalLocation", "Info"))
	// „Port=1I:Box=1:Bay=1“
	if strings.Contains(place, "=") {
		place = strings.NewReplacer("=", " ", ":", " ").Replace(place)
	}
	size := d.num("CapacityGB")
	if n := d.num("CapacityBytes"); n != nil {
		size = new(*n / 1e9)
	} else if n := d.num("CapacityMiB"); size == nil && n != nil {
		size = new(*n * 1.048576 / 1000)
	}
	name, model := either(d.str("Location"), d.str("Name"), d.str("Id")), d.str("Model")
	p := part{
		kind: kDrive, name: name, level: l, state: state, value: sized(size), serial: d.str("SerialNumber"),
		life: life, doubt: life != nil && *life == 0 && used == nil && l == fine, unworn: wear == "OK", place: when(place != name, place), note: when(model != name, model),
	}.tidy()
	at := slices.IndexFunc(r.m.parts, func(o part) bool { return p.serial != "" && o.kind == kDrive && o.serial == p.serial })
	if at < 0 {
		r.m.add(p)
		return
	}
	// Auf dem zweiten Weg steht manchmal, was auf dem ersten fehlt.
	known := &r.m.parts[at]
	*known = known.worse(p)
	if p.life != nil && (known.life == nil || known.doubt) {
		known.life, known.doubt = p.life, p.doubt
	}
	known.unworn = known.unworn || p.unworn
	known.place = either(known.place, when(place != known.name, place))
	known.note = either(known.note, p.note)
}

// drives läuft, wenn alle Wege gelesen sind. Erst dann steht fest, wie die Laufwerke heißen und welche Angaben zum Verschleiß stimmen.
func (r *redfish) drives(start int) {
	count, number := map[string]int{}, map[string]int{}
	for _, p := range r.m.parts[start:] {
		if p.kind == kDrive {
			count[p.name]++
		}
	}
	for i := range r.m.parts[start:] {
		p := &r.m.parts[start+i]
		if p.kind != kDrive {
			continue
		}
		// Manche Karten nennen nur die Bauart, dann unterscheidet sie der Steckplatz.
		if name := p.name; count[name] > 1 {
			number[name]++
			if p.place != "" {
				p.name, p.place, p.note = p.place, "", name
			} else {
				p.name = strings.TrimSpace(fmt.Sprintf("%s %d", name, number[name]))
			}
		}
		// Nicht jede Karte kennt die Werte jeder SSD, manche melden dann 0 %. Solange sonst nichts dafür spricht, ist das kein Ausfall.
		if p.doubt && p.unworn {
			p.life, p.note = nil, joined(" · ", p.note, "meldet 0 % Restlebensdauer, gilt laut Karte aber nicht als verschlissen")
		} else if p.doubt && p.level == fine {
			p.life, p.level, p.state = nil, warn, "meldet 0 % Restlebensdauer, sonst in Ordnung"
		}
	}
}

func volume(v page) (part, bool) {
	l, here := health(v)
	if !here {
		return part{}, false
	}
	var work page
	if list := v.list("Operations"); len(list) > 0 {
		work = list[0]
	}
	// „RAID1“, „1“ und „RAID 1“ sind dasselbe.
	raid := either(v.str("RAIDType"), before("RAID", v.str("Raid")), v.str("VolumeType"))
	if startsWith(raid, "RAID") && len(raid) > 4 && raid[4] >= '0' && raid[4] <= '9' {
		raid = "RAID " + raid[4:]
	}
	var size *float64
	if n := v.num("CapacityBytes"); n != nil {
		size = new(*n / 1e9)
	} else if n := v.num("CapacityMiB"); n != nil {
		size = new(*n * 1.048576 / 1000)
	}
	state := "ausgefallen"
	if l == warn {
		state = "nicht vollständig"
	}
	if what := strings.ToLower(work.str("OperationName")); strings.Contains(what, "rebuild") || strings.Contains(what, "reconstruct") {
		l, state = max(l, warn), "wird wiederhergestellt"
		if done := work.num("PercentageComplete"); done != nil {
			state += ", " + show(*done) + " %"
		}
	}
	return part{kind: kVolume, name: either(v.str("LogicalDriveName"), v.str("DisplayName"), v.str("Name"), v.str("Id")), level: l, state: state, value: joined(", ", raid, sized(size)), size: size}.tidy(), true
}

// ---- Gehäuse ----

func (r *redfish) chassis(c page) {
	groups := func(owners []page) (list []page) {
		for _, o := range owners {
			list = append(list, o.list("Redundancy")...)
		}
		return list
	}
	thermal := r.page(c.link("Thermal"), "Temperaturen und Lüfter")
	if fans := thermal.list("Fans"); len(fans) > 0 || len(thermal.list("Temperatures")) > 0 {
		r.fans(fans)
		for _, t := range thermal.list("Temperatures") {
			r.temperature(t, first(t.num("ReadingCelsius"), t.num("CurrentReading")))
		}
		r.spare(append(thermal.list("Redundancy"), groups(fans)...), kFanSpare)
	} else if newer := c.link("ThermalSubsystem"); newer != "" {
		subsystem := r.page(newer, "Temperaturen und Lüfter")
		r.fans(r.members(subsystem.link("Fans"), "Lüfter", mostMembers))
		r.spare(subsystem.list("FanRedundancy"), kFanSpare)
		metrics := r.page(subsystem.link("ThermalMetrics"), "Temperaturen")
		r.m.inlet = first(r.m.inlet, metrics.num("TemperatureSummaryCelsius", "Intake", "Reading"))
		// Hier fehlt der Zustand. Den hat nur die Seite des einzelnen Fühlers, und die gibt es am Stück nur, wenn die Karte zusammenfassen kann.
		var sensors []page
		if r.expand != "" {
			for _, s := range r.members(c.link("Sensors"), "Temperaturen", mostMembers) {
				if s.str("ReadingType") == "Temperature" {
					sensors = append(sensors, s)
				}
			}
		}
		if len(sensors) == 0 {
			sensors = metrics.list("TemperatureReadingsCelsius")
		}
		for _, t := range sensors {
			r.temperature(t, t.num("Reading"))
		}
	}

	power := r.page(c.link("Power"), "Netzteile")
	control := power.list("PowerControl")
	if supplies := power.list("PowerSupplies"); len(supplies) > 0 || len(control) > 0 {
		if len(control) > 0 {
			r.m.watts = first(r.m.watts, control[0].positive("PowerConsumedWatts"))
		}
		r.supplies(supplies)
		r.spare(append(power.list("Redundancy"), groups(supplies)...), kPowerSpare)
		for _, v := range power.list("Voltages") {
			if l, here := health(v); here {
				r.m.add(part{kind: kVoltage, name: v.str("Name"), level: l, value: with(v.num("ReadingVolts"), "V")})
			}
		}
	} else if newer := c.link("PowerSubsystem"); newer != "" {
		subsystem := r.page(newer, "Netzteile")
		r.supplies(r.members(subsystem.link("PowerSupplies"), "Netzteile", mostMembers))
		r.spare(subsystem.list("PowerSupplyRedundancy"), kPowerSpare)
	}
	if environment := c.link("EnvironmentMetrics"); r.m.watts == nil && environment != "" {
		r.m.watts = r.page(environment, "Verbrauch").positive("PowerWatts", "Reading")
	}
}

func (r *redfish) fans(fans []page) {
	for i, f := range fans {
		l, here := health(f)
		if !here {
			continue
		}
		reading, unit := first(f.num("Reading"), f.num("CurrentReading")), either(f.str("ReadingUnits"), f.str("Units"))
		if percent := f.num("SpeedPercent", "Reading"); percent != nil {
			reading, unit = percent, "Percent"
		}
		shown := "U/min"
		if unit == "Percent" {
			shown = "%"
			if reading != nil {
				r.m.fanAt(*reading)
			}
		}
		r.m.add(part{kind: kFan, name: numbered(either(f.str("Name"), f.str("FanName"), f.str("MemberId")), i, len(fans)), level: l,
			state: when(reading != nil && *reading == 0 && l == bad, "steht"), value: with(reading, shown)})
	}
}

func (r *redfish) temperature(t page, celsius *float64) {
	l, here := health(t)
	// Manche Karten melden für einen nicht belegten Fühler 0 Grad.
	if celsius == nil || *celsius == 0 || !here {
		return
	}
	over := func(old, now string) bool {
		limit := first(t.positive(old), t.positive("Thresholds", now, "Reading"))
		return limit != nil && *celsius >= *limit
	}
	if over("UpperThresholdCritical", "UpperCritical") {
		l = bad
	} else if over("UpperThresholdNonCritical", "UpperCaution") {
		l = max(l, warn)
	}
	source := t.link("DataSourceUri")
	name := either(t.str("Name"), t.str("DeviceName"), t.str("MemberId"), source[strings.LastIndexByte(source, '/')+1:])
	if r.m.inlet == nil && t.str("PhysicalContext") == "Intake" {
		r.m.inlet = celsius
	}
	r.m.temperature(name, *celsius, l, show(*celsius)+" °C, zu heiß")
}

func (r *redfish) supplies(supplies []page) {
	for i, p := range supplies {
		l, here := health(p)
		if !here {
			continue
		}
		name := numbered(either(p.str("Name"), p.str("MemberId")), i, len(supplies))
		// iLO nennt alle Netzteile gleich, unterscheiden lassen sie sich nur am Einschub.
		if bay := first(p.num("Oem", "Hpe", "BayNumber"), p.num("Oem", "Hp", "BayNumber")); bay != nil {
			name = show(*bay)
		}
		state := when(l == bad, "ausgefallen")
		if volts := p.num("LineInputVoltage"); volts != nil && *volts == 0 {
			state = "kein Strom"
		}
		r.m.add(part{kind: kPower, name: name, level: l, state: state, value: with(first(p.num("PowerOutputWatts"), p.num("LastPowerOutputWatts"), p.num("PowerInputWatts")), "W"), note: p.str("Model")})
	}
}

func (r *redfish) spare(groups []page, kind string) {
	for _, g := range groups {
		if l, here := health(g); g.at("Status").object() && here && l > fine {
			r.m.sum(kind, "", warn, "verloren")
			return
		}
	}
}

// ---- Protokoll ----

func (r *redfish) log(owners []page) {
	const area = "Protokoll"
	for _, owner := range owners {
		services := owner.link("LogServices")
		if services == "" {
			continue
		}
		paths := map[string]string{}
		for _, e := range entries(r.page(services, area)) {
			path := e.link()
			short := strings.TrimRight(path, "/")
			if id := either(e.str("Id"), short[strings.LastIndexByte(short, '/')+1:]); paths[id] == "" {
				paths[id] = path
			}
		}
		for _, name := range logNames {
			if paths[name] == "" {
				continue
			}
			service := r.page(paths[name], area)
			list := service.link("Entries")
			if list == "" {
				continue
			}
			if r.m.clock.IsZero() {
				r.m.clock = service.time("DateTime")
			}
			for _, e := range r.entries(list, area) {
				r.entry(e)
			}
			return
		}
	}
}

// entries: Stehen die Einträge nicht gleich in der Liste, reichen die ersten und letzten. Manche Karten beginnen mit dem neuesten, andere mit dem ältesten.
func (r *redfish) entries(path, area string) []page {
	p := r.expanded(path, area)
	all := entries(p)
	if len(all) > 0 && all[0].fields() > 1 {
		// Bei mehreren Seiten kann das Neueste auf der letzten stehen.
		for i := 1; i < mostPages; i++ {
			next := following(p)
			if next == "" {
				break
			}
			p = r.page(next, area)
			all = append(all, entries(p)...)
		}
		return all
	}
	if n := len(all); n > mostSingle {
		all = slices.Concat(all[:mostSingle/2], all[n-mostSingle/2:])
	}
	return r.linked(all, area)
}

func (r *redfish) entry(e page) {
	hpe := oem(e)
	if rate(either(e.str("Severity"), e.str("MessageSeverity"))) == fine || e.yes("Resolved") || hpe.yes("Repaired") {
		return
	}
	at, text := e.time("Created"), e.str("Message")
	if at.IsZero() || text == "" {
		return
	}
	if again := hpe.time("Updated"); again.After(at) {
		at = again
	}
	r.m.log = append(r.m.log, incident{at, short(text, 160, "…")})
}
