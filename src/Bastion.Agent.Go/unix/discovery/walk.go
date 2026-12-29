//go:build unix

package discovery

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/logs"
	"bastion-agent/unix/sys"
)

// walkOrder ist der Auftrag „Alle SNMP-Werte lesen“. Von selbst startet der Agent das nie.
type walkOrder struct {
	// Id ist dieser Lauf. Der Server nimmt nur Teile an, deren Lauf er kennt.
	Id, Device string
	Host       string
	Access     *snmpAccess
	Max        int
	Vendor     bool
	// Roots sind die Nummern, die mit allem darunter gelesen werden (ab 0.106.0). Leer heißt: alles.
	Roots []string
	// TimeoutMs gilt für den ersten Versuch, jeder weitere wartet entsprechend länger. 0 = wie bisher.
	TimeoutMs int
	Retries   *int
}

// walkPart ist ein Teil des Ergebnisses. Der letzte sagt, wie es ausging. Limited heißt: Die Höchstzahl ist erreicht, es fehlen Werte.
type walkPart struct {
	Id, Device string
	Values     []snmpValue
	Finished   bool
	Limited    bool
	Error      *string
}

const (
	valuesPerPart = 500
	partEvery     = 2 * time.Second
	parallelWalks = 4
	maxWalk       = 10 * time.Minute
	maxWalkCount  = 100_000
)

type walkRun struct {
	id   string
	stop context.CancelFunc
}

var walks = struct {
	sync.Mutex
	running map[string]walkRun // nach Gerät
}{running: map[string]walkRun{}}

func walkAction(_ context.Context, h feature.Host, r feature.Request) feature.Result {
	walks.Lock()
	defer walks.Unlock()
	switch r.Args["op"] {
	case "stop":
		id := r.Args["id"]
		if id == "" {
			return feature.Failed(badOrder)
		}
		for _, run := range walks.running {
			if run.id == id {
				run.stop()
			}
		}
		return feature.Done("Abgebrochen.")
	case "start":
		var order walkOrder
		if json.Unmarshal([]byte(r.Args["order"]), &order) != nil || order.Host == "" || order.Access == nil {
			return feature.Failed(badOrder)
		}
		if len(walks.running) >= parallelWalks {
			return feature.Failed(fmt.Sprintf("Dieses Gerät liest gerade schon %d andere aus. Bitte kurz warten.", parallelWalks))
		}
		if _, busy := walks.running[order.Device]; busy {
			return feature.Failed("Das Gerät wird gerade schon ausgelesen.")
		}
		ctx, stop := context.WithTimeout(context.Background(), maxWalk)
		walks.running[order.Device] = walkRun{order.Id, stop}
		go func() {
			defer func() {
				stop()
				walks.Lock()
				delete(walks.running, order.Device)
				walks.Unlock()
			}()
			runWalk(ctx, order, func(p walkPart) (known bool, err error) {
				err = h.Invoke(&known, "ReportSnmpWalk", p)
				return known, err
			})
		}()
		return feature.Done("Die Werte werden gelesen.")
	}
	return feature.Failed(badOrder)
}

// runWalk schickt die Werte in Teilen an report. Kennt der Server den Lauf nicht mehr, hört es auf.
func runWalk(ctx context.Context, order walkOrder, report func(walkPart) (bool, error)) {
	start := time.Now()
	sent, count, limited := start, 0, false
	part := make([]snmpValue, 0, valuesPerPart)
	var lost error
	send := func(finished bool, problem string) bool {
		known, err := report(walkPart{order.Id, order.Device, part, finished, limited, sys.Str(problem)})
		part, sent = part[:0], time.Now()
		if err != nil {
			lost = err
		} else if !known && !finished {
			lost = errors.New("vom Server abgebrochen")
		}
		return lost == nil
	}
	err := func() error {
		ip, ok := resolve(ctx, order.Host)
		if !ok {
			return snmpFailure(unresolved)
		}
		c := newSnmp(ctx, ip, *order.Access)
		defer c.close()
		if order.TimeoutMs > 0 {
			c.patience(order.TimeoutMs, order.Retries)
		}
		most := min(max(order.Max, 1), maxWalkCount)
		take := func(v snmpValue) bool {
			if count == most {
				limited = true
				return false
			}
			count++
			part = append(part, v)
			return len(part) < valuesPerPart && time.Since(sent) < partEvery || send(false, "")
		}
		if len(order.Roots) > 0 {
			return c.walkRoots(order.Roots, take)
		}
		return c.walk(order.Vendor, take)
	}()
	problem := ""
	switch failure := snmpFailure(""); {
	case lost != nil:
	case errors.As(err, &failure):
		problem = string(failure)
	case errors.Is(err, context.DeadlineExceeded):
		problem = fmt.Sprintf("Nach %.0f Minuten beendet.", maxWalk.Minutes())
	case err != nil:
		problem = "Abgebrochen."
	case count == 0 && len(order.Roots) == 0:
		problem = "Das Gerät liefert keine Werte. Darf der Benutzer oder die Community alles lesen?"
	}
	if lost == nil {
		send(true, problem)
	}
	if lost != nil {
		// Ohne Verbindung merkt der Server von selbst, dass nichts mehr kommt.
		logs.Info(source, "SNMP-Werte von %s nicht übertragen: %v", order.Host, lost)
		return
	}
	if problem != "" {
		problem = ", " + problem
	}
	logs.Info(source, "SNMP-Werte von %s: %d in %.0f s%s", order.Host, count, time.Since(start).Seconds(), problem)
}

func resolve(ctx context.Context, host string) (netip.Addr, bool) {
	if ip, err := netip.ParseAddr(host); err == nil {
		return ip.Unmap(), true
	}
	list, err := net.DefaultResolver.LookupNetIP(ctx, "ip4", host)
	if err != nil || len(list) == 0 {
		return netip.Addr{}, false
	}
	return list[0].Unmap(), true
}
