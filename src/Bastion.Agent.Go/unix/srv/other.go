//go:build unix && !linux

// Package srv kennt Serverdienste nur unter Linux.
package srv

import "context"

func Certificates(context.Context) []CertUse { return nil }
