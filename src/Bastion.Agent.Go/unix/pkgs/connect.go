//go:build unix

package pkgs

import (
	"context"
	"time"

	"bastion-agent/feature"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/report"
	"bastion-agent/unix/sys"
)

// Actions sind die Aufträge dieses Pakets.
var Actions = sys.Actions{"sw.list": SoftwareAction, "sw.uninstall": Uninstall, "updates.list": Updates.List, "updates.action": Updates.Action, "apps.search": Search, "apps.versions": Versions, "apps.catalog": Catalog}

func init() {
	s := small()
	if !Supported() || s == nil && sys.Appliance() {
		return
	}
	if s == nil {
		parts.Actions(Actions, "sw.list")
		parts.Section("software", "sw.list", func(ctx context.Context) (any, error) {
			return Installed(ctx), nil
		})
		parts.Health("rebootPending", func(context.Context) (any, error) { on, _ := RebootPending(); return on, nil })
		parts.Health("rebootReasons", func(context.Context) (any, error) { _, why := RebootPending(); return sys.List(why), nil })
	} else {
		// Programme und Neustart meldet dort der Kern. Angeboten wird nur, was die Paketverwaltung auch kann.
		mine := sys.Actions{"updates.list": Updates.List, "updates.action": Updates.Action}
		if s.search != nil {
			mine["apps.search"], mine["apps.versions"] = Search, Versions
		}
		if s.verbs["uninstall"] != nil {
			mine["sw.uninstall"] = Uninstall
		}
		parts.Actions(mine)
	}
	parts.Area("updates.list", func(context.Context) (any, error) { return Updates.Snapshot(), nil })
	parts.Health("osUpdates", func(context.Context) (any, error) {
		if n := Updates.Count(); n != nil {
			return *n, nil
		}
		return nil, nil
	})
	parts.Health("appUpdateList", func(context.Context) (any, error) {
		if list := Updates.Software(); list != nil {
			return list, nil
		}
		return nil, nil
	})
	feature.OnStart(func(ctx context.Context, h feature.Host) {
		Updates.Restore()
		// Nach einer Suche soll der Server den neuen Stand gleich sehen, nicht erst mit dem nächsten Inventar.
		for seen, tick := Updates.Revision(), time.NewTicker(5*time.Second); ; {
			select {
			case <-ctx.Done():
				tick.Stop()
				return
			case <-tick.C:
			}
			if now := Updates.Revision(); now != seen && h.Connected() {
				seen = now
				h.WantInventory()
			}
		}
	})
	feature.OnConnected(func(ctx context.Context, h feature.Host) {
		Updates.Watch(ctx, func(list []Job) error { return h.Invoke(nil, "ReportInstallQueue", list) })
	})
	feature.OnConnected(func(ctx context.Context, h feature.Host) {
		report.Reports.Send(ctx, func(_ context.Context, e *report.Entry) bool {
			return h.Invoke(nil, "ReportInstall", e) != nil && !h.Connected()
		})
	})
	feature.OnConnected(func(ctx context.Context, h feature.Host) {
		for {
			select {
			case <-ctx.Done():
				return
			case r := <-Updates.finished:
				if h.Invoke(nil, "ReportJobResult", r) != nil && !h.Connected() {
					Updates.back(r)
					return
				}
			}
		}
	})
}

// back legt ein Ergebnis zurück, das nicht mehr ankam.
func (m *manager) back(r Finished) {
	select {
	case m.finished <- r:
	default:
	}
}
