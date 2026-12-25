//go:build unix

package firewall

import (
	"context"

	"bastion-agent/unix/parts"
)

func init() {
	parts.Actions(Actions)
	parts.Health("firewall", func(ctx context.Context) (any, error) {
		if kind := Kind(ctx); kind != "" {
			return kind, nil
		}
		return nil, nil
	})
	parts.Area("fw.list", func(ctx context.Context) (any, error) {
		if packed, err := Snapshot(ctx); packed != "" || err != nil {
			return packed, err
		}
		return nil, nil
	})
}
