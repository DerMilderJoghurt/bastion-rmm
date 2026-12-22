package main

import (
	"image"

	"github.com/jezek/xgb"
	"github.com/jezek/xgb/randr"
	"github.com/jezek/xgb/xproto"
)

func monitors(conn *xgb.Conn, root xproto.Window) (out []image.Rectangle) {
	if randr.Init(conn) != nil {
		return nil
	}
	r, err := randr.GetScreenResourcesCurrent(conn, root).Reply()
	if err != nil {
		return nil
	}
	for _, crtc := range r.Crtcs {
		if c, err := randr.GetCrtcInfo(conn, crtc, 0).Reply(); err == nil && c.Width > 0 {
			out = append(out, image.Rect(int(c.X), int(c.Y), int(c.X)+int(c.Width), int(c.Y)+int(c.Height)))
		}
	}
	return out
}
