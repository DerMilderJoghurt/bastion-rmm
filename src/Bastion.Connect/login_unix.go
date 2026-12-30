//go:build !windows

package main

import "os/exec"

// findFreeRDP: Nur FreeRDP nimmt ein Kennwort an, ohne dass es in einer Befehlszeile steht.
func findFreeRDP() string {
	for _, name := range []string{"xfreerdp3", "xfreerdp", "sdl-freerdp3", "sdl-freerdp", "/opt/homebrew/bin/xfreerdp", "/opt/homebrew/bin/sdl-freerdp", "/usr/local/bin/xfreerdp", "/usr/local/bin/sdl-freerdp"} {
		if path, err := exec.LookPath(name); err == nil {
			return path
		}
	}
	return ""
}

// loginHint sagt vorher, wenn auf diesem PC kein Programm das gespeicherte Kennwort annehmen kann.
func loginHint(c Config) string {
	if !c.hasLogin() || findFreeRDP() != "" {
		return ""
	}
	return "Das gespeicherte Kennwort lässt sich hier nicht übergeben, dafür braucht dieser Computer das Programm FreeRDP."
}
