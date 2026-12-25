//go:build unix

package discovery

import (
	"context"
	"encoding/json"
	"errors"
	"math"
	"sync"
	"time"

	"bastion-agent/feature"
	"bastion-agent/unix/sys"
)

// deviceTarget ist ein Gerät ohne Agent (Switch, NAS, Drucker). Fehlt Snmp oder Tr064, ist es nicht eingeschaltet. Full liest zusätzlich
// Systeminformationen und Schnittstellen aus.
type deviceTarget struct {
	Id, Host string
	Ping     bool
	Snmp     *snmpAccess
	Tr064    *tr064Access
	Full     bool
}

type deviceResult struct {
	Id         string
	Ip         *string // fehlt, wenn der Name sich nicht auflösen ließ
	Mac        *string
	PingMs     *float64
	SnmpOk     bool
	SnmpError  *string
	Tr064Ok    bool
	Tr064Error *string
	System     *snmpSystem
	Interfaces []snmpInterface
	Tr064      *tr064Dto
	Error      *string
}

const (
	maxTargets      = 200
	parallelTargets = 24
	// Kürzer als die Wartezeit des Servers, damit der den Grund erfährt.
	deviceLimit = 38 * time.Second
)

// devicesAction fragt Geräte ohne Agent ab: Ping, SNMP und TR-064. Wann und welche, bestimmt der Server.
func devicesAction(ctx context.Context, _ feature.Host, r feature.Request) feature.Result {
	var targets []deviceTarget
	if json.Unmarshal([]byte(r.Args["targets"]), &targets) != nil || len(targets) == 0 || len(targets) > maxTargets {
		return feature.Failed(badOrder)
	}
	ctx, stop := context.WithTimeout(ctx, deviceLimit)
	defer stop()
	p := newPinger()
	defer p.close()
	results := make([]deviceResult, len(targets))
	indexes := make([]int, len(targets))
	for i, t := range targets {
		indexes[i], results[i] = i, deviceResult{Id: t.Id, Error: sys.Ptr("Zu viele Geräte auf einmal.")}
	}
	each(ctx, indexes, parallelTargets, func(i int) { results[i] = checkDevice(ctx, p, targets[i]) })
	return answer("", results)
}

func checkDevice(ctx context.Context, p *pinger, t deviceTarget) deviceResult {
	result := deviceResult{Id: t.Id}
	ip, ok := resolve(ctx, t.Host)
	if !ok {
		result.Error = sys.Ptr(unresolved)
		return result
	}
	result.Ip = sys.Ptr(ip.String())
	var group sync.WaitGroup
	if t.Ping {
		group.Go(func() {
			for range 3 {
				if took, ok := p.ping(ctx, ip, pingTimeout); ok {
					result.PingMs = sys.Ptr(math.Round(float64(took.Microseconds())/100) / 10)
					return
				}
			}
		})
	}
	if t.Snmp != nil {
		group.Go(func() {
			c := newSnmp(ctx, ip, *t.Snmp)
			defer c.close()
			err := c.check()
			if err == nil && t.Full {
				result.System, result.Interfaces, err = c.read()
			}
			result.SnmpOk = err == nil
			if failure := snmpFailure(""); errors.As(err, &failure) {
				result.SnmpError = sys.Ptr(string(failure))
			} else if err != nil {
				result.SnmpError = sys.Ptr("Das Gerät antwortet zu langsam, die Abfrage wurde nicht fertig.")
			}
		})
	}
	if t.Tr064 != nil {
		group.Go(func() {
			router, problem := readRouter(ctx, ip, *t.Tr064, t.Full, tr064Port)
			result.Tr064, result.Tr064Ok, result.Tr064Error = router, router != nil, sys.Str(problem)
		})
	}
	group.Wait()
	if t.Full {
		if mac, ok := neighbours()[ip]; ok {
			result.Mac = &mac
		}
	}
	return result
}
