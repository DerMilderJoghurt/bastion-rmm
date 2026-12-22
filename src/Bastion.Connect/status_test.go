package main

import (
	"context"
	"errors"
	"net"
	"path/filepath"
	"strconv"
	"testing"
	"time"
)

func TestTrayFollowsEveryVPN(t *testing.T) {
	dir := t.TempDir()
	path := func(slot int) string { return filepath.Join(dir, strconv.Itoa(slot)) }
	stops := make(chan int, 4)
	open := func(slot int) func() {
		l, err := net.Listen("unix", path(slot))
		if err != nil {
			t.Fatal(err)
		}
		ctx, cancel := context.WithCancel(context.Background())
		go shareStatus(ctx, l, VpnStatus{Device: "SRV-" + strconv.Itoa(slot), Mode: "device", Address: "198.18.3.7", Since: time.Unix(int64(slot), 0)}, func() { stops <- slot })
		return func() { cancel(); l.Close() }
	}
	changes := make(chan struct{}, 16)
	w := newWatcher(func(slot int) (net.Conn, error) { return net.Dial("unix", path(slot)) }, func() { changes <- struct{}{} })
	closeA, closeB := open(0), open(3)
	defer closeB()
	w.look()
	w.look() // Bekanntes nicht doppelt
	if l := w.list(); len(l) != 2 || l[0].Device != "SRV-0" || l[1].Slot != 3 {
		t.Fatal(l)
	}
	w.stop(3)
	w.stop(5) // gibt es nicht
	select {
	case slot := <-stops:
		if slot != 3 {
			t.Fatal(slot)
		}
	case <-time.After(3 * time.Second):
		t.Fatal(errors.New("Trennen kam nicht an"))
	}
	<-changes
	<-changes
	closeA()
	select {
	case <-changes:
	case <-time.After(3 * time.Second):
		t.Fatal("Ende nicht bemerkt")
	}
	if l := w.list(); len(l) != 1 || l[0].Slot != 3 {
		t.Fatal(l)
	}
}
