package main

import (
	"errors"
	"net"
	"sync"
	"time"
	"unicode/utf16"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	procCredWrite  = advapi32.NewProc("CredWriteW")
	procCredDelete = advapi32.NewProc("CredDeleteW")
)

const (
	credGeneric        = 1
	credPersistSession = 1 // spätestens mit der Abmeldung ist er weg
	credLife           = 3 * time.Minute
)

type credential struct {
	Flags              uint32
	Type               uint32
	TargetName         *uint16
	Comment            *uint16
	LastWritten        windows.Filetime
	CredentialBlobSize uint32
	CredentialBlob     *byte
	Persist            uint32
	AttributeCount     uint32
	Attributes         uintptr
	TargetAlias        *uint16
	UserName           *uint16
}

func loginHint(Config) string { return "" }

// lendLogin legt den Zugang für mstsc in die Anmeldeinformationsverwaltung. Das Ergebnis nimmt ihn wieder heraus,
// spätestens nach drei Minuten geschieht das von selbst: Dann ist die Anmeldung vorbei.
func lendLogin(c Config, addr *net.TCPAddr) (func(), error) {
	target, err := windows.UTF16PtrFromString("TERMSRV/" + addr.IP.String())
	if err != nil {
		return nil, err
	}
	user, err := windows.UTF16PtrFromString(c.account())
	if err != nil {
		return nil, err
	}
	secret := utf16.Encode([]rune(c.Password))
	cred := credential{Type: credGeneric, TargetName: target, UserName: user, Persist: credPersistSession,
		CredentialBlobSize: uint32(len(secret) * 2), CredentialBlob: (*byte)(unsafe.Pointer(&secret[0]))}
	ok, _, _ := procCredWrite.Call(uintptr(unsafe.Pointer(&cred)), 0)
	clear(secret)
	if ok == 0 {
		return nil, errors.New("Windows hat den Zugang für Remotedesktop nicht angenommen.")
	}
	back := sync.OnceFunc(func() { _, _, _ = procCredDelete.Call(uintptr(unsafe.Pointer(target)), credGeneric, 0) })
	timer := time.AfterFunc(credLife, back)
	return func() { timer.Stop(); back() }, nil
}
