package sessions

import (
	"context"
	"errors"
	"sync"
	"time"

	"github.com/ebitengine/purego"

	"bastion-agent/feature"
	"bastion-agent/logs"
)

var notify struct {
	sync.Mutex
	tokens []int32
	check  func(token int32, changed *int32) uint32
}

func init() {
	feature.OnStart(func(ctx context.Context, _ feature.Host) {
		if err := listen(); err != nil {
			logs.Warn("Sitzungen", "Meldungen zum Ausschalten sind nicht verfügbar: %v", err)
			return
		}
		go func() {
			for {
				select {
				case <-ctx.Done():
					return
				case <-time.After(2 * time.Second):
					poll()
				}
			}
		}()
	})
}

func listen() error {
	library, err := purego.Dlopen("/usr/lib/libSystem.B.dylib", purego.RTLD_LAZY|purego.RTLD_GLOBAL)
	if err != nil {
		return err
	}
	var add func(name string, token *int32) uint32
	for name, target := range map[string]any{"notify_register_check": &add, "notify_check": &notify.check} {
		at, err := purego.Dlsym(library, name)
		if err != nil {
			return err
		}
		purego.RegisterFunc(target, at)
	}
	notify.Lock()
	defer notify.Unlock()
	for _, name := range []string{"shutdownInitiated", "restartinitiated", "logoutcancelled"} {
		var token, first int32
		if add("com.apple.system.loginwindow."+name, &token) != 0 {
			notify.tokens = nil
			return errors.New("notify(3) antwortet nicht")
		}
		notify.check(token, &first) // Die erste Abfrage meldet immer etwas.
		notify.tokens = append(notify.tokens, token)
	}
	return nil
}

func poll() {
	notify.Lock()
	defer notify.Unlock()
	if len(notify.tokens) != 3 {
		return
	}
	var changed [3]bool
	for i, token := range notify.tokens {
		var value int32
		changed[i] = notify.check(token, &value) == 0 && value != 0
	}
	signals.apply(changed[0], changed[1], changed[2])
}
