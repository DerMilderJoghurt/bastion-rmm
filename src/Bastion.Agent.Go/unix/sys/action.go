//go:build unix

package sys

import (
	"context"
	"runtime"
)

// Args sind die Parameter eines Auftrags. Fehlendes ist leer.
type Args map[string]string

// Result ist die Antwort auf einen Auftrag, wie AgentActionResult im .NET-Teil.
type Result struct {
	Ok      bool     `json:"ok"`
	Message string   `json:"message"`
	Output  *string  `json:"output"`
	Partial []string `json:"partial"`
}

// Request ist ein Auftrag vom Server.
type Request struct {
	Kind string
	Args Args
	// User ist der Techniker, für das Log und für Einträge, die seinen Namen tragen.
	User string
}

// Action führt einen Auftrag aus.
type Action func(ctx context.Context, r Request) Result

// Actions sammelt, was die Pakete anbieten: Art des Auftrags und wer ihn ausführt.
type Actions map[string]Action

func Ok(message string) Result   { return Result{Ok: true, Message: message} }
func Fail(message string) Result { return Result{Message: message} }

// Data ist eine geglückte Antwort mit JSON.
func Data(message string, v any) Result {
	return Result{Ok: true, Message: message, Output: Ptr(JSON(v))}
}

// Text ist eine geglückte Antwort mit fertigem Text.
func Text(message, output string) Result { return Result{Ok: true, Message: message, Output: &output} }

const (
	// JobPrefix: Das Ergebnis kommt später als eigener Bericht nach.
	JobPrefix = "job:"
	// ReportPrefix: Ursache und Protokoll eines Fehlers kommen gleich nach.
	ReportPrefix = "report:"

	Mac   = runtime.GOOS == "darwin"
	Linux = runtime.GOOS == "linux"
)
