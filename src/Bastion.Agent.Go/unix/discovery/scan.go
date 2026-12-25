//go:build unix

package discovery

import (
	"cmp"
	"context"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"slices"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/tool"
	"bastion-agent/unix/sys"
)

// scanDto ist Stand oder Ergebnis eines Netzwerkscans. FinishedUtc fehlt, solange er läuft. Limited heißt: Das Netz ist größer, durchsucht
// wurden nur die Adressen um das Gerät herum.
type scanDto struct {
	Id          string
	StartedUtc  time.Time
	FinishedUtc *time.Time
	Percent     int
	Networks    []string
	Limited     bool
	Hosts       []scanHost
	Error       *string
}

type scanHost struct {
	Ip            string
	Mac, Name     *string
	Ports         []int
	Self, Gateway bool
}

const (
	// Ein /22 sind 1022 Adressen. Größere Netze würden zu lange dauern.
	minBits  = 22
	maxPorts = 128

	parallelPings, parallelConnects, parallelNames = 128, 256, 32

	pingTimeout, connectTimeout, nameTimeout = time.Second, time.Second, 3 * time.Second
	// So lange braucht das System höchstens, bis es einen verschwundenen Nachbarn als solchen erkennt.
	neighbourCheck = 9 * time.Second
)

// Hinter einem Router hilft die Tabelle der Nachbarn nicht, und Windows beantwortet dort oft keinen Ping. Wer in einem eigenen Bereich
// schweigt, wird deshalb noch auf diesen Ports angesprochen.
var knock = []int{445, 443, 80, 22, 3389}

// scans kennt den letzten Scan. Es läuft immer nur einer.
var scans struct {
	sync.Mutex
	last *scanDto
}

func scanAction(_ context.Context, h feature.Host, r feature.Request) feature.Result {
	switch r.Args["op"] {
	case "state":
		scans.Lock()
		defer scans.Unlock()
		if scans.last == nil {
			return feature.Done("")
		}
		return answer("", scans.last)
	case "start":
		ranges, problem := parseRanges(r.Args["ranges"])
		if problem != "" {
			return feature.Failed(problem)
		}
		scans.Lock()
		defer scans.Unlock()
		if scans.last != nil && scans.last.FinishedUtc == nil {
			return answer("Der Scan läuft schon.", scans.last)
		}
		started := scanDto{Id: newId(), StartedUtc: time.Now().UTC(), Networks: []string{}, Hosts: []scanHost{}}
		scans.last = &started
		go runScan(h, started, parsePorts(r.Args["ports"]), ranges, len(ranges) == 0 || r.Args["local"] == "1")
		return answer("Scan gestartet.", started)
	}
	return feature.Failed("Unbekannter Auftrag.")
}

func newId() string {
	b := make([]byte, 16)
	_, _ = rand.Read(b)
	return hex.EncodeToString(b)
}

func parsePorts(text string) []int {
	var ports []int
	for p := range strings.SplitSeq(text, ",") {
		if n, err := strconv.Atoi(strings.TrimSpace(p)); err == nil && n > 0 && n <= 65535 && !slices.Contains(ports, n) && len(ports) < maxPorts {
			ports = append(ports, n)
		}
	}
	return ports
}

// plan bringt die Netze auf das durchsuchbare Maß. Bei großen bleibt der Teil um die eigene Adresse.
func plan(all []found) (networks []netip.Prefix, limited bool) {
	addresses := 0
	for _, f := range gatewaysFirst(all) {
		if f.bits < 1 || f.bits > 30 {
			continue
		}
		net := network(f.ip, max(f.bits, minBits))
		limited = limited || f.bits < minBits
		if slices.Contains(networks, net) {
			continue
		}
		if addresses += 1 << (32 - net.Bits()); addresses > maxAddresses {
			return networks, true
		}
		networks = append(networks, net)
	}
	return networks, limited
}

func gatewaysFirst(all []found) []found {
	rank := map[bool]int{true: 0, false: 1}
	return slices.SortedStableFunc(slices.Values(all), func(a, b found) int { return cmp.Compare(rank[a.gateway], rank[b.gateway]) })
}

func runScan(h feature.Host, scan scanDto, ports []int, ranges []span, local bool) {
	start := time.Now()
	done, err := doScan(scan, ports, ranges, local)
	if err != nil {
		logs.Warn(source, "Netzwerkscan fehlgeschlagen: %v", err)
		done.Error = sys.Ptr(err.Error())
	} else {
		logs.Info(source, "Netzwerkscan fertig: %d Geräte in %s, %.0f s", len(done.Hosts), strings.Join(done.Networks, ", "), time.Since(start).Seconds())
	}
	done.FinishedUtc, done.Percent = sys.Ptr(time.Now().UTC()), 100
	scans.Lock()
	scans.last = &done
	scans.Unlock()
	// Ist der Server gerade nicht da, holt er das Ergebnis beim nächsten Nachfragen ab.
	if err = h.Invoke(nil, "ReportNetworkScan", done); err != nil {
		logs.Debug(source, "Netzwerkscan nicht gemeldet: %v", err)
	}
}

type target struct {
	ip        netip.Addr
	mac, name *string
	// Hat selbst geantwortet, nicht nur in der Tabelle der Nachbarn gestanden.
	answered      atomic.Bool
	self, gateway bool
	mu            sync.Mutex
	ports         []int
}

func (t *target) dto() scanHost {
	slices.Sort(t.ports)
	return scanHost{t.ip.String(), t.mac, t.name, sys.List(t.ports), t.self, t.gateway}
}

func doScan(scan scanDto, ports []int, ranges []span, local bool) (_ scanDto, err error) {
	defer func() {
		if e := recover(); e != nil {
			err = fmt.Errorf("%v", e)
		}
	}()
	routes := gateways()
	all := localAddresses(routes)
	var networks []netip.Prefix
	if local {
		networks, scan.Limited = plan(all)
	}
	if len(networks) == 0 && len(ranges) == 0 {
		return scan, errors.New("Das Gerät hängt in keinem Netz, das sich durchsuchen lässt.")
	}
	var wanted []span
	for _, n := range networks {
		first, last := ends(n)
		wanted = append(wanted, span{first, last, n.String()})
	}
	wanted = append(wanted, ranges...)

	exits := map[netip.Addr]bool{}
	for _, list := range routes {
		for _, ip := range list {
			exits[ip] = true
		}
	}
	own := ownAddresses()
	machine, _ := os.Hostname()
	machine, _, _ = strings.Cut(machine, ".")
	var hosts []*target
	seen := map[netip.Addr]bool{}
	for _, w := range wanted {
		if !slices.Contains(scan.Networks, w.text) {
			scan.Networks = append(scan.Networks, w.text)
		}
		for _, ip := range w.hosts() {
			if seen[ip] {
				continue
			}
			seen[ip] = true
			t := &target{ip: ip, gateway: exits[ip]}
			if mac, ok := own[ip]; ok {
				t.self, t.mac, t.name = true, mac, sys.Str(machine)
				t.answered.Store(true)
			}
			hosts = append(hosts, t)
		}
	}
	progress := func(percent int) {
		scans.Lock()
		defer scans.Unlock()
		if last := scans.last; last != nil && last.Id == scan.Id && percent > last.Percent {
			now := *last
			now.Percent, now.Networks, now.Limited = percent, scan.Networks, scan.Limited
			scans.last = &now
		}
	}

	// 1. Wer ist da? Der Ping sorgt nebenbei dafür, dass das System jede Adresse einmal per ARP sucht.
	ctx := context.Background()
	p := newPinger()
	defer p.close()
	table := map[netip.Addr]string{}
	var done atomic.Int64
	for range 2 {
		silent := filter(hosts, func(t *target) bool { return !t.answered.Load() && table[t.ip] == "" })
		each(ctx, silent, parallelPings, func(t *target) {
			if _, ok := p.ping(ctx, t.ip, pingTimeout); ok {
				t.answered.Store(true)
			}
			progress(int(done.Add(1) * 50 / int64(len(hosts)*2)))
		})
		table = neighbours()
	}
	attached := func(ip netip.Addr) bool {
		return slices.ContainsFunc(all, func(f found) bool { return f.bits > 0 && f.bits <= 30 && isHost(network(f.ip, f.bits), ip) })
	}
	each(ctx, filter(hosts, func(t *target) bool { return !t.answered.Load() && !attached(t.ip) }), parallelPings, func(t *target) {
		var group sync.WaitGroup
		for _, port := range knock {
			group.Go(func() {
				if probe(t.ip, port) != silentPort {
					t.answered.Store(true)
				}
			})
		}
		group.Wait()
	})
	pinged := time.Now()
	present := presentHosts(hosts, table)

	// 2. Ports und Namen der gefundenen Geräte.
	done.Store(0)
	steps := int64(max(1, len(present)*(len(ports)+1)))
	step := func() { progress(int(50 + done.Add(1)*45/steps)) }
	type knockAt struct {
		t    *target
		port int
	}
	var doors []knockAt
	for _, t := range present {
		for _, port := range ports {
			doors = append(doors, knockAt{t, port})
		}
	}
	var group sync.WaitGroup
	group.Go(func() {
		each(ctx, doors, parallelConnects, func(k knockAt) {
			defer step()
			state := probe(k.t.ip, k.port)
			if state == silentPort {
				return
			}
			k.t.answered.Store(true)
			if state == openPort {
				k.t.mu.Lock()
				k.t.ports = append(k.t.ports, k.port)
				k.t.mu.Unlock()
			}
		})
	})
	group.Go(func() {
		each(ctx, present, parallelNames, func(t *target) {
			defer step()
			if t.self {
				return
			}
			other := make(chan string, 1)
			go func() { other <- netbiosName(ctx, t.ip, connectTimeout) }()
			name := reverseName(ctx, t.ip)
			netbios := <-other
			if netbios != "" {
				t.answered.Store(true)
			}
			t.name = sys.Str(tool.FirstOf(name, sys.Clean(netbios)))
		})
	})
	group.Wait()

	// 3. Wer nur in der Tabelle stand, kann auch gerade erst verschwunden sein.
	if slices.ContainsFunc(present, func(t *target) bool { return !t.answered.Load() }) {
		time.Sleep(neighbourCheck - time.Since(pinged))
		present = presentHosts(hosts, neighbours())
	}
	for _, t := range present {
		scan.Hosts = append(scan.Hosts, t.dto())
	}
	return scan, nil
}

func filter[T any](list []T, keep func(T) bool) []T {
	var some []T
	for _, v := range list {
		if keep(v) {
			some = append(some, v)
		}
	}
	return some
}

func presentHosts(hosts []*target, table map[netip.Addr]string) []*target {
	known := map[string]bool{}
	for _, t := range hosts {
		if mac, ok := table[t.ip]; ok {
			t.mac = &mac
		}
		if t.answered.Load() && t.mac != nil {
			known[*t.mac] = true
		}
	}
	// Manche Router antworten per ARP für jede Adresse. Solche Doppelgänger sind keine Geräte.
	count := map[string]int{}
	for _, mac := range table {
		count[mac]++
	}
	return filter(hosts, func(t *target) bool {
		mac, ok := table[t.ip]
		return t.answered.Load() || ok && !known[mac] && count[mac] <= 4
	})
}

type portState int

const (
	silentPort portState = iota
	refusedPort
	openPort
)

// probe klopft an einem Port an. Wer ablehnt, ist auch da.
func probe(ip netip.Addr, port int) portState {
	c, err := net.DialTimeout("tcp4", net.JoinHostPort(ip.String(), strconv.Itoa(port)), connectTimeout)
	switch {
	case err == nil:
		c.Close()
		return openPort
	case errors.Is(err, syscall.ECONNREFUSED):
		return refusedPort
	}
	return silentPort
}

func reverseName(ctx context.Context, ip netip.Addr) string {
	ctx, stop := context.WithTimeout(ctx, nameTimeout)
	defer stop()
	names, err := net.DefaultResolver.LookupAddr(ctx, ip.String())
	if err != nil || len(names) == 0 {
		return ""
	}
	name := sys.Clean(strings.TrimRight(names[0], "."))
	if _, err := netip.ParseAddr(name); err == nil || len(name) > 253 {
		return ""
	}
	return name
}
