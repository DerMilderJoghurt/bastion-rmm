package main

import (
	"bufio"
	"crypto/rand"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"net"
	"os"
	"regexp"
	"strconv"
	"strings"
	"time"
	"unsafe"

	"github.com/Microsoft/go-winio"
	"golang.org/x/sys/windows"
)

// Das Setup läuft ohne Administratorrechte und bleibt offen. Nur die eigentliche Installation startet daneben mit
// Rechten und meldet ihren Fortschritt über eine Pipe, deren Name zufällig ist.

type progressFunc func(done float64, step string)

const progressPipe = `\\.\pipe\BastionConnectSetup-`

var (
	progressPipePattern = regexp.MustCompile(`^\\\\\.\\pipe\\BastionConnectSetup-[0-9a-f]{32}$`)
	pShellExecuteEx     = shell32.NewProc("ShellExecuteExW")

	errDeclined = errors.New("Ohne Administratorrechte lässt sich " + appName + " nicht installieren.")
)

type shellExecuteInfo struct {
	Size       uint32
	Mask       uint32
	Hwnd       windows.HWND
	Verb       *uint16
	File       *uint16
	Parameters *uint16
	Directory  *uint16
	Show       int32
	InstApp    windows.Handle
	IDList     uintptr
	Class      *uint16
	KeyClass   windows.Handle
	HotKey     uint32
	Icon       windows.Handle
	Process    windows.Handle
}

func installElevated(owner windows.HWND, progress progressFunc) error {
	if windows.GetCurrentProcessToken().IsElevated() {
		return install(progress)
	}
	random := make([]byte, 16)
	_, _ = rand.Read(random)
	name := progressPipe + hex.EncodeToString(random)
	// Der Besitzer und Administratoren: Die Rechte können von einem anderen Konto kommen.
	listener, err := winio.ListenPipe(name, &winio.PipeConfig{SecurityDescriptor: "D:P(D;;GA;;;NU)(A;;GA;;;SY)(A;;GA;;;OW)(A;;GRGW;;;BA)"})
	if err != nil {
		return err
	}
	defer listener.Close()

	exe, err := os.Executable()
	if err != nil {
		return err
	}
	const noCloseProcess, noAsync = 0x40, 0x100
	info := shellExecuteInfo{Mask: noCloseProcess | noAsync, Hwnd: owner, Show: windows.SW_HIDE}
	info.Verb, _ = windows.UTF16PtrFromString("runas")
	info.File, _ = windows.UTF16PtrFromString(exe)
	info.Parameters, _ = windows.UTF16PtrFromString("install " + name)
	info.Size = uint32(unsafe.Sizeof(info))
	if ok, _, err := pShellExecuteEx.Call(uintptr(unsafe.Pointer(&info))); ok == 0 {
		if errors.Is(err, windows.ERROR_CANCELLED) {
			return errDeclined
		}
		return err
	}
	if info.Process != 0 {
		defer windows.CloseHandle(info.Process)
		go func() { // Endet der Helfer, ohne sich zu melden, wartet hier niemand ewig.
			_, _ = windows.WaitForSingleObject(info.Process, windows.INFINITE)
			time.Sleep(500 * time.Millisecond)
			listener.Close()
		}()
	}
	conn, err := listener.Accept()
	if err != nil {
		return errors.New("Die Installation wurde unerwartet beendet.")
	}
	defer conn.Close()
	return readProgress(conn, progress)
}

func readProgress(r io.Reader, progress progressFunc) error {
	lines := bufio.NewScanner(r)
	for lines.Scan() {
		kind, rest, _ := strings.Cut(lines.Text(), "\t")
		switch kind {
		case "ok":
			return nil
		case "error":
			return errors.New(rest)
		case "step":
			number, step, _ := strings.Cut(rest, "\t")
			if done, err := strconv.ParseFloat(number, 64); err == nil {
				progress(done, step)
			}
		}
	}
	return errors.New("Die Installation wurde unerwartet beendet.")
}

// installFor ist der Helfer mit Administratorrechten.
func installFor(pipe string) error {
	if !progressPipePattern.MatchString(pipe) {
		return errors.New("Unbekannter Aufruf.")
	}
	timeout := 10 * time.Second
	conn, err := winio.DialPipe(pipe, &timeout) // anonym, die Gegenstelle kann sich nicht als Administrator ausgeben
	if err != nil {
		return err
	}
	defer conn.Close()
	err = install(func(done float64, step string) { fmt.Fprintf(conn, "step\t%.2f\t%s\n", done, step) })
	report(conn, err)
	return nil
}

// installQuiet installiert ohne Fenster und Rückfragen, für das Skript aus Bastion. Ein Fehler steht in der Ausgabe.
func installQuiet() int {
	err := errDeclined
	if windows.GetCurrentProcessToken().IsElevated() {
		err = install(func(float64, string) {})
	}
	if err != nil {
		fmt.Println(err)
		return 1
	}
	return 0
}

func report(conn net.Conn, err error) {
	if err == nil {
		_, _ = io.WriteString(conn, "ok\n")
		return
	}
	_, _ = io.WriteString(conn, "error\t"+strings.ReplaceAll(err.Error(), "\n", " ")+"\n")
}
