//go:build unix

package virt

import (
	"context"
	"io"
	"net/http"

	"bastion-agent/unix/pkgs"
	"bastion-agent/unix/sys"
)

// Actions sind die Aufträge dieses Pakets.
var Actions = sys.Actions{
	"docker.list": listContainers, "docker.action": containerAction, "docker.logs": containerLogs, "docker.detail": containerDetail,
	"pve.list": listGuests, "pve.snapshots": guestSnapshots, "pve.detail": guestDetail, "pve.action": guestAction,
}

func init() {
	pkgs.Sources = append(pkgs.Sources, pkgs.Source{Name: "Docker-Images", Scan: scanImages})
}

func readAll(r *http.Response) string {
	defer r.Body.Close()
	data, _ := io.ReadAll(io.LimitReader(r.Body, 1<<20))
	return string(data)
}

// ContainerDetails und die beiden folgenden liefern die Einzelheiten zu einem Eintrag, für das Inventar.
func ContainerDetails(ctx context.Context, c Container) sys.Result {
	return containerDetail(ctx, sys.Request{Args: sys.Args{"id": c.Id}})
}

func GuestDetails(ctx context.Context, g Guest) sys.Result {
	return guestDetail(ctx, sys.Request{Args: sys.Args{"id": g.Id, "node": g.Node}})
}

func GuestSnapshots(ctx context.Context, g Guest) sys.Result {
	return guestSnapshots(ctx, sys.Request{Args: sys.Args{"id": g.Id, "node": g.Node}})
}
