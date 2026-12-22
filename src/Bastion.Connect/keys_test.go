package main

import "testing"

func TestKeysLink(t *testing.T) {
	r, ok := parseKeysLink("bastion-connect://keys?server=https%3A%2F%2Frmm.example.com&code=0f1e2d3c")
	if !ok || r.Server != "https://rmm.example.com" || validKeysCode(r.Code) != nil {
		t.Fatal(r, ok)
	}
	if _, ok := parseKeysLink("bastion-connect://open?mode=ssh"); ok {
		t.Fatal("ein anderer Link")
	}
	if _, err := parseLink("bastion-connect://keys?code=0f1e2d3c"); err == nil {
		t.Fatal("keine Verbindung")
	}
	for _, code := range []string{"", "0f1e2d3", "0F1E2D3C", "0f1e2d3c0", "0f1e2d3x"} {
		if validKeysCode(code) == nil {
			t.Fatal(code)
		}
	}
	if m := []rune(keysMarker("8000000f")); len(m) != 32 || m[0] != '\u200c' || m[1] != '\u200b' || m[27] != '\u200b' || m[28] != '\u200c' {
		t.Fatalf("%U", m)
	}
}

func TestOnlyKeysOfWindowsAndBrowserAreRenamed(t *testing.T) {
	for _, c := range []struct {
		vk              uint32
		ctrl, alt, want bool
	}{
		{vkLeftWin, false, false, true}, {vkRightWin, false, false, true}, {vkPrint, false, false, true},
		{vkTab, false, false, false}, {vkTab, false, true, true}, {vkTab, true, false, true},
		{vkEscape, false, false, false}, {vkEscape, true, false, true}, {vkF4, false, true, true}, {vkF4, false, false, false},
		{vkSpace, false, true, true}, {vkSpace, true, false, false},
		{'W', true, false, true}, {'W', false, false, false}, {'N', true, false, true}, {'T', true, false, true},
		{'Q', true, true, false}, {'E', true, true, false}, {'N', true, true, false}, // AltGr
		{'V', true, false, false}, {'L', false, false, false}, {0x2e, true, true, false},
	} {
		alias, ok := keyAlias(c.vk, c.ctrl, c.alt)
		if ok != c.want || ok && (alias < vkFree || alias >= vkHello) {
			t.Errorf("%x Strg=%v Alt=%v: %x %v", c.vk, c.ctrl, c.alt, alias, ok)
		}
	}
}
