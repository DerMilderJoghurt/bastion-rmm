//go:build unix

package ha_test

import (
	"context"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"

	"bastion-agent/unix/ha"
	"bastion-agent/unix/ha/hatest"
	"bastion-agent/unix/sys"
)

func ids(list []ha.Update) (found []string) {
	for _, u := range list {
		found = append(found, u.ID)
	}
	return found
}

func TestUpdatesOhneDieEigeneApp(t *testing.T) {
	hatest.Start(t)
	list, err := ha.Updates()
	if err != nil || !slices.Equal(ids(list), []string{"core_mosquitto", "core"}) {
		t.Fatalf("%v %v", ids(list), err)
	}
	if err := ha.Upgrade(t.Context(), "abcd1234_bastion_agent", func(string) {}); err == nil || !strings.Contains(err.Error(), "nicht selbst aktualisieren") {
		t.Fatal(err)
	}
}

func TestUpgradeSichertVorherUndRäumtNurEigenesWeg(t *testing.T) {
	s := hatest.Start(t)
	t.Setenv("BASTION_DATA_DIR", t.TempDir())
	if err := os.WriteFile(filepath.Join(sys.DataDir(), "ha-backups.json"), []byte(`{"core":"cccc3333","core_mosquitto":"aaaa1111"}`), 0o600); err != nil {
		t.Fatal(err)
	}
	if err := ha.Upgrade(t.Context(), "core_mosquitto", func(string) {}); err != nil {
		t.Fatal(err)
	}
	calls := s.Called()
	want := []string{`POST /backups/new/partial {"addons":["core_mosquitto"],"background":true,"homeassistant":false,"name":"Bastion: Mosquitto broker 6.5.0 vor dem Update"}`,
		`POST /store/addons/core_mosquitto/update {"background":true}`, `DELETE /backups/aaaa1111`}
	if !slices.Equal(calls, want) {
		t.Fatalf("%q", calls)
	}
	list := map[string]string{}
	sys.Load(filepath.Join(sys.DataDir(), "ha-backups.json"), &list)
	if list["core"] != "cccc3333" || list["core_mosquitto"] == "aaaa1111" || list["core_mosquitto"] == "" {
		t.Fatalf("%v", list)
	}
}

func TestOhneSicherungKeinUpdate(t *testing.T) {
	s := hatest.Start(t)
	t.Setenv("BASTION_DATA_DIR", t.TempDir())
	s.Refuse["/backups/new/partial"] = "'BackupManager.do_backup_partial' blocked from execution, not enough free space (0.4GB) left on the device"
	err := ha.Upgrade(t.Context(), ha.Core, func(string) {})
	if err == nil || !strings.Contains(err.Error(), "zu wenig Speicherplatz") {
		t.Fatal(err)
	}
	for _, c := range s.Called() {
		if strings.Contains(c, "/core/update") {
			t.Fatal(c)
		}
	}
}

// Core geht nach einem gescheiterten Update still auf die alte Version zurück. Die Sicherung davor bleibt dann stehen, die alte auch.
func TestZurückgenommenesUpdateFälltAuf(t *testing.T) {
	s := hatest.Start(t)
	t.Setenv("BASTION_DATA_DIR", t.TempDir())
	s.Broken = ha.Core
	if err := ha.Upgrade(t.Context(), ha.Core, func(string) {}); err == nil || !strings.Contains(err.Error(), "2026.12.1") {
		t.Fatal(err)
	}
	for _, c := range s.Called() {
		if strings.HasPrefix(c, "DELETE") {
			t.Fatal(c)
		}
	}
}

func TestKennungenKommenNichtUngeprüftInDenWeg(t *testing.T) {
	s := hatest.Start(t)
	for _, slug := range []string{"../core/stop", "self", "", "a b", "A_b", "x/uninstall"} {
		if ha.ValidSlug(slug) {
			t.Error(slug)
		}
		if ha.Uninstall(t.Context(), slug) == nil || ha.Upgrade(t.Context(), slug, func(string) {}) == nil {
			t.Error(slug)
		}
	}
	if ha.Uninstall(t.Context(), "abcd1234_bastion_agent") == nil || len(s.Called()) != 0 {
		t.Error(s.Called())
	}
}

func TestProtokollOhneFarbenUndNurDieLetztenZeilen(t *testing.T) {
	hatest.Start(t)
	text, err := ha.Log(context.Background(), "/core/logs", 2)
	if err != nil || text != "/core/logs Zeile 19\n/core/logs Zeile 20" {
		t.Fatalf("%q %v", text, err)
	}
}
