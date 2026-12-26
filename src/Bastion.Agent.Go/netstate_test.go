//go:build unix

package main

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestMdArrays(t *testing.T) {
	list := mdArrays(strings.Split(`Personalities : [raid1] [raid5]
md1 : active raid5 sda3[0] sdb3[1] sdc3[3]
      7794127240 blocks super 1.0 level 5, 512k chunk, algorithm 2 [3/3] [UUU]

md2 : active raid1 sdd3[0]
      1943559616 blocks super 1.0 [2/1] [U_]
      [==>..................]  recovery = 12.6% (244905984/1943559616) finish=127.5min speed=33440K/sec

md9 : active raid1 sda1[0] sdb1[1]
      530048 blocks super 1.0 [32/2] [UU______________________________]

md7 : inactive sdf1[0](S)
unused devices: <none>`, "\n"))
	want := []devicePart{{"raid", "md1", "in Ordnung", "ok"}, {"raid", "md2", "1 von 2 Festplatten, wird wiederhergestellt (12.6%)", "bad"}, {"raid", "md9", "in Ordnung", "ok"}, {"raid", "md7", "nicht aktiv", "bad"}}
	if len(list) != len(want) {
		t.Fatalf("%+v", list)
	}
	for i := range want {
		if list[i] != want[i] {
			t.Errorf("%+v, erwartet %+v", list[i], want[i])
		}
	}
}

func TestPools(t *testing.T) {
	list := parsePools([]string{"zroot\tONLINE", "daten\tDEGRADED", "alt\tFAULTED", ""})
	if len(list) != 3 || list[0].Level != "ok" || list[1].State != "eingeschränkt" || list[2].State != "FAULTED" {
		t.Errorf("%+v", list)
	}
}

func TestFansAndTemperatures(t *testing.T) {
	root := t.TempDir()
	dir := filepath.Join(root, "class/hwmon/hwmon0")
	if err := os.MkdirAll(dir, 0o755); err != nil {
		t.Fatal(err)
	}
	for name, text := range map[string]string{"fan1_input": "1200\n", "fan1_label": "CPU\n", "fan2_input": "0\n", "fan3_input": "0\n", "fan3_alarm": "1\n", "temp1_input": "48500\n", "temp2_input": "255000\n"} {
		if err := os.WriteFile(filepath.Join(dir, name), []byte(text), 0o644); err != nil {
			t.Fatal(err)
		}
	}
	fans := readFans(filepath.Join(root, "class/hwmon"))
	if len(fans) != 2 || fans[0] != (devicePart{"fan", "CPU", "1200 U/min", "ok"}) || fans[1].Level != "bad" {
		t.Errorf("%+v", fans)
	}
	if got := hottest(thermalZones(root)); got != 48.5 {
		t.Errorf("%v", got)
	}
}
