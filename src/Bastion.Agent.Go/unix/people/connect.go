//go:build unix

package people

import (
	"context"

	"bastion-agent/feature"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

func init() {
	// Ohne useradd (Alpine, eingebettete Geräte) bleibt es bei der Liste des Kerns.
	if sys.Appliance() || !sys.Mac && !sys.Which("useradd") {
		return
	}
	parts.Actions(Actions, "users.list")
	if sys.Linux {
		parts.Section("users", "users.list", Inventory)
	}
	feature.OnConnected(func(context.Context, feature.Host) { keeper.connected() })
	feature.OnStart(keeper.run)
}
