package screen

import "testing"

func TestCombo(t *testing.T) {
	var c combo
	if c.key(keyDelete, true) || c.key(keyLeftCtrl, true) || c.key(keyDelete, true) || c.key(keyRightAlt, true) {
		t.Fatal("zu früh")
	}
	if !c.key(keyDelete, true) || c.key(keyDelete, false) {
		t.Fatal("Strg+Alt+Entf nicht erkannt")
	}
	c.key(keyLeftCtrl, false)
	if c.key(keyDelete, true) {
		t.Fatal("ohne Strg erkannt")
	}
}

func TestInputNumbers(t *testing.T) { // Werte aus linux/input.h, 64 Bit
	if request(false, 0x90, 4) != 0x40044590 || request(true, 0x18, 96) != 0x80604518 || request(true, 0x21, 96) != 0x80604521 {
		t.Fatal("falsche Nummern")
	}
	var power, mouse, keyboard keyBits
	set := func(k *keyBits, keys ...int) {
		for _, key := range keys {
			k[key/8] |= 1 << (key % 8)
		}
	}
	set(&power, 116, 114, 115)
	set(&mouse, btnLeft)
	set(&keyboard, keyA, keyZ)
	if power.usable() || !mouse.usable() || !keyboard.usable() {
		t.Fatal("falsche Geräte")
	}
}
