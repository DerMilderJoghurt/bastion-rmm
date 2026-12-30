package main

import (
	"bytes"
	"errors"
	"image"
	"image/jpeg"
	"unsafe"

	"golang.org/x/sys/windows"
)

var (
	pGetDC           = user32.NewProc("GetDC")
	pReleaseDC       = user32.NewProc("ReleaseDC")
	pSystemMetrics   = user32.NewProc("GetSystemMetrics")
	pCreateMemoryDC  = gdi32.NewProc("CreateCompatibleDC")
	pCreateMemoryBmp = gdi32.NewProc("CreateCompatibleBitmap")
	pSelectGdi       = gdi32.NewProc("SelectObject")
	pBitBlt          = gdi32.NewProc("BitBlt")
	pReadBitmap      = gdi32.NewProc("GetDIBits")
	pDeleteGdi       = gdi32.NewProc("DeleteObject")
	pDeleteMemoryDC  = gdi32.NewProc("DeleteDC")
	errNoScreen      = errors.New("screen")
	jpegQuality      = &jpeg.Options{Quality: 85}
)

func openURL(url string) error {
	file, err := windows.UTF16PtrFromString(url)
	if err != nil {
		return err
	}
	return windows.ShellExecute(0, nil, file, nil, nil, windows.SW_SHOWNORMAL)
}

// screenPhoto nimmt alle Bildschirme auf.
func screenPhoto() ([]byte, error) {
	metric := func(i uintptr) int32 { v, _, _ := pSystemMetrics.Call(i); return int32(v) }
	x, y, w, h := metric(76), metric(77), metric(78), metric(79)
	if w < 1 || h < 1 {
		return nil, errNoScreen
	}
	screen, _, _ := pGetDC.Call(0)
	if screen == 0 {
		return nil, errNoScreen
	}
	defer pReleaseDC.Call(0, screen)
	memory, _, _ := pCreateMemoryDC.Call(screen)
	defer pDeleteMemoryDC.Call(memory)
	bitmap, _, _ := pCreateMemoryBmp.Call(screen, uintptr(w), uintptr(h))
	if bitmap == 0 {
		return nil, errNoScreen
	}
	defer pDeleteGdi.Call(bitmap)
	old, _, _ := pSelectGdi.Call(memory, bitmap)
	const copyAll = 0x00CC0020 | 0x40000000 // auch durchscheinende Fenster
	ok, _, _ := pBitBlt.Call(memory, 0, 0, uintptr(w), uintptr(h), screen, uintptr(x), uintptr(y), copyAll)
	pSelectGdi.Call(memory, old)
	if ok == 0 {
		return nil, errNoScreen
	}
	head := struct {
		Size                   uint32
		Width, Height          int32
		Planes, Bits           uint16
		Compression, ImageSize uint32
		X, Y                   int32
		Used, Important        uint32
	}{Size: 40, Width: w, Height: -h, Planes: 1, Bits: 32}
	img := image.NewRGBA(image.Rect(0, 0, int(w), int(h)))
	if n, _, _ := pReadBitmap.Call(screen, bitmap, 0, uintptr(h), uintptr(unsafe.Pointer(&img.Pix[0])), uintptr(unsafe.Pointer(&head)), 0); n == 0 {
		return nil, errNoScreen
	}
	for i := 0; i < len(img.Pix); i += 4 {
		img.Pix[i], img.Pix[i+2], img.Pix[i+3] = img.Pix[i+2], img.Pix[i], 0xff
	}
	var out bytes.Buffer
	err := jpeg.Encode(&out, img, jpegQuality)
	return out.Bytes(), err
}
