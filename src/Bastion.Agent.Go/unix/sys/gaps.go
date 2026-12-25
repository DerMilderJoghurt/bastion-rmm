//go:build unix

package sys

import (
	"context"
	"sync/atomic"
)

// Beim Auslesen sehen „nichts da“ und „keine Antwort“ gleich aus. Kurz nach dem Start und beim Herunterfahren antwortet
// manches nicht, und der Server hielte Leeres für den neuen Stand. Eine Lücke steht deshalb am Kontext des Laufs.

type gapKey struct{}

type gapMark struct {
	set   atomic.Bool
	outer *gapMark
}

// Note merkt: Hier fehlt etwas, obwohl es das geben könnte. Was es auf dem Gerät gar nicht gibt, ist keine Lücke.
func Note(ctx context.Context) {
	mark, _ := ctx.Value(gapKey{}).(*gapMark)
	for ; mark != nil; mark = mark.outer {
		mark.set.Store(true)
	}
}

// Watch gibt einen Kontext zurück, der Lücken sammelt, und eine Abfrage, ob es welche gab.
func Watch(ctx context.Context) (context.Context, func() bool) {
	outer, _ := ctx.Value(gapKey{}).(*gapMark)
	mark := &gapMark{outer: outer}
	return context.WithValue(ctx, gapKey{}, mark), mark.set.Load
}
