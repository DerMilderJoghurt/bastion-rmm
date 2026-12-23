package main

import "testing"

func TestForeignMounts(t *testing.T) {
	got := foreignMounts(`22 1 8:2 / / rw - ext4 /dev/sda2 rw
23 22 0:21 / /proc rw - proc proc rw
24 22 0:35 /@home /home rw - btrfs /dev/sda3 rw
25 22 0:40 / /mnt/Netz\040Laufwerk rw - cifs //server.example/daten rw
26 22 0:41 / /daten rw - autofs auto rw
27 26 8:17 / /daten rw - xfs /dev/sdb1 rw
28 22 0:42 / /tmp rw - tmpfs tmpfs rw
kaputt`)
	if len(got) != 2 || !got["/proc"] || !got["/mnt/Netz Laufwerk"] {
		t.Fatal(got)
	}
}
