//go:build unix && !linux

package screen

import "errors"

type noInputs struct{}

func (noInputs) grab() error { return errors.New("Das geht auf diesem System nicht.") }
func (noInputs) free()       {}

func newInputs(func()) inputs { return noInputs{} }
func hasInputs() bool         { return false }
