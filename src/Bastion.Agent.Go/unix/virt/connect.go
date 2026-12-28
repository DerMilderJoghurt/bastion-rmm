//go:build unix

package virt

import (
	"context"
	"maps"

	"bastion-agent/feature"
	"bastion-agent/unix/parts"
	"bastion-agent/unix/sys"
)

func init() {
	kept := maps.Clone(Actions)
	for kind, area := range map[string]string{"docker.detail": "docker.details", "pve.detail": "pve.details", "pve.snapshots": "pve.snaps"} {
		run := Actions[kind]
		kept[kind] = func(ctx context.Context, r sys.Request) sys.Result {
			got := run(ctx, r)
			if got.Ok {
				parts.Put(area, r.Args["id"], sys.Val(got.Output))
			}
			return got
		}
	}
	parts.Actions(kept)
	present := func(on bool) (any, error) {
		if on {
			return true, nil
		}
		return nil, nil
	}
	parts.Health("docker", func(context.Context) (any, error) { return present(HasDocker()) })
	parts.Health("proxmox", func(context.Context) (any, error) { return present(IsProxmox()) })
	parts.Health("proxmoxVersion", func(ctx context.Context) (any, error) {
		if v := ProxmoxVersion(ctx); v != "" {
			return v, nil
		}
		return nil, nil
	})
	parts.Area("docker.list", func(ctx context.Context) (any, error) {
		if !HasDocker() {
			return nil, nil
		}
		return parts.Output(listContainers(ctx, sys.Request{}))
	})
	parts.Area("pve.list", func(ctx context.Context) (any, error) {
		if !IsProxmox() {
			return nil, nil
		}
		return parts.Output(listGuests(ctx, sys.Request{}))
	})
	// Einzelheiten zu jeder VM und jedem Container: bei vielen eine Abfrage je Eintrag, deshalb nicht jede Stunde.
	parts.SlowArea("docker.details", 6, func(ctx context.Context) (any, error) {
		if !HasDocker() {
			return nil, nil
		}
		list, err := Containers(ctx)
		if err != nil {
			return nil, nil // sagt schon docker.list
		}
		return parts.Details(ctx, list, func(c Container) string { return c.Id }, ContainerDetails), nil
	})
	guests := func(kind string, query func(context.Context, Guest) sys.Result) {
		parts.SlowArea(kind, 6, func(ctx context.Context) (any, error) {
			if !IsProxmox() {
				return nil, nil
			}
			list, problem := Guests(ctx)
			if problem != "" {
				return nil, nil
			}
			return parts.Details(ctx, list, func(g Guest) string { return g.Id }, query), nil
		})
	}
	guests("pve.details", GuestDetails)
	guests("pve.snaps", GuestSnapshots)
	feature.OnStart(watch)
}
