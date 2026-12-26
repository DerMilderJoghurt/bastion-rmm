//go:build unix

//go:debug x509negativeserial=1

// Das Programm eines einzelnen Sensors für Agents, die ihn noch nicht mitbringen. Gestartet wird es nur vom Agent, siehe unix/checks/programs.go.
package main

import (
	"fmt"
	"os"
	"slices"

	"bastion-agent/unix/checks"
)

func main() {
	if len(os.Args) < 2 {
		fmt.Fprintln(os.Stderr, "Dieses Programm startet der Bastion-Agent.")
		os.Exit(2)
	}
	if err := checks.Serve(os.Args[1], slices.Contains(os.Args[2:], "--check"), os.Stdin, os.Stdout); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
