package main

import (
	"testing"

	"github.com/jezek/xgb/xproto"
)

func TestLetterOfKey(t *testing.T) {
	german := []xproto.Keysym{'q', 'Q', 'q', 'Q', '@', 0x7d9}
	umlaut := []xproto.Keysym{0xfc, 0xdc}
	for _, c := range []struct {
		keys  []xproto.Keysym
		state uint16
		want  rune
	}{
		{german, 0, 'q'}, {german, xproto.ModMaskShift, 'Q'}, {german, xproto.ModMask5, '@'}, {german, xproto.ModMaskLock, 'Q'},
		{umlaut, 0, 'ü'}, {umlaut, xproto.ModMaskShift, 'Ü'}, {umlaut, xproto.ModMaskLock, 'Ü'}, {umlaut, xproto.ModMask5, 'ü'},
		{[]xproto.Keysym{0x01000451, 0}, xproto.ModMaskShift, 'ё'}, {[]xproto.Keysym{0xffe1}, 0, 0},
		{[]xproto.Keysym{'a', 'A', 0x010000e4, 0x010000c4}, 1 << 13, 'ä'},
	} {
		if got := letterOf(c.keys, c.state); got != c.want {
			t.Errorf("%x %x: %q statt %q", c.keys, c.state, got, c.want)
		}
	}
}
