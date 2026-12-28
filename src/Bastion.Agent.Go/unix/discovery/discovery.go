//go:build unix

// Package discovery sieht sich das Netz um das Gerät herum an: Netzwerkscan, Geräte ohne Agent (Ping, SNMP, TR-064), alle SNMP-Werte
// eines Geräts und das Steuern eines Routers. Es läuft auf Linux, macOS und FreeBSD und braucht dort nur arp und netstat.
//
// Aufträge und Berichte liest und schreibt der Server mit großen Anfangsbuchstaben. Die Felder heißen darum ohne eigene Namen wie in
// Bastion.Shared.
package discovery

import (
	"context"
	"sync"

	"bastion-agent/feature"
	"bastion-agent/unix/sys"
)

const source = "Netz"

func init() {
	feature.RegisterAction("net.scan", scanAction)
	feature.RegisterAction("net.device", devicesAction)
	feature.RegisterAction("net.control", controlAction)
	feature.RegisterAction("net.walk", walkAction)
	feature.RegisterAction("net.ssh", sshAction)
	feature.RegisterAction("net.rest", restAction)
	feature.RegisterAction("net.flow", flows.action)
	feature.RegisterAction("net.traps", traps.action)
}

const (
	badOrder   = "Ungültiger Auftrag."
	unresolved = "Der Name lässt sich im Netz des überwachenden Geräts nicht auflösen."
)

func answer(message string, v any) feature.Result {
	text := sys.JSON(v)
	return feature.Result{Ok: true, Message: message, Output: &text}
}

// each arbeitet die Liste ab, höchstens parallel zugleich, und kehrt danach zurück. Endet ctx, bleibt der Rest liegen.
func each[T any](ctx context.Context, list []T, parallel int, work func(T)) {
	slots := make(chan struct{}, parallel)
	var group sync.WaitGroup
	defer group.Wait()
	for _, item := range list {
		select {
		case slots <- struct{}{}:
			group.Go(func() {
				defer func() { <-slots }()
				work(item)
			})
		case <-ctx.Done():
			return
		}
	}
}
