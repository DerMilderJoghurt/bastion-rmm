//go:build unix && !darwin

package device

// Drives braucht nur der Mac, unter Linux liest sie der Kern.
func Drives() []Drive { return nil }
