//go:build unix

package basics

import (
	"fmt"
	"strings"
	"testing"
	"time"
)

func seen(list []scriptVariable) string {
	var parts []string
	for _, v := range list {
		parts = append(parts, fmt.Sprintf("%s:%s=%s%s", v.Name, v.Type, v.Value, strings.Join(v.Items, "|")))
	}
	return strings.Join(parts, " ")
}

func TestVariablenBash(t *testing.T) {
	wanted, all := `{"edition":"5","return":["knr","fehlt"],"values":[{"name":"Zugang","type":"password","value":"Geheim1"}]}`, `{"edition":"5","all":true,"values":[{"name":"Zugang","type":"password","value":"Geheim1"}]}`
	for _, c := range []struct{ setup, script, output, variables string }{
		{wanted, "knr=00123; anderes=5; echo hallo", "hallo", "knr:text=00123"},
		{wanted, "knr=5; exit 2", "", "knr:text=5"},
		{wanted, "set -euo pipefail; knr=5; false; knr=6", "", "knr:text=5"},
		{wanted, "echo a", "a", ""},
		{wanted, "knr=\"x $Zugang\"; printf ohne", "ohne", "knr:text=x ***"},
		{wanted, "yes 0123456789 | head -c 9000000; knr=7", "*", "knr:text=7"},
		{all, "a=(1 'zwei x'); mein_kennwort=abc; Zugang=neu; b=$'1\\n2'; echo $Zugang", "neu", "a:list=1|zwei x b:text=1\n2 mein_kennwort:secret="},
	} {
		r := command(testId, "bash", c.script, 20*time.Second, setupOf(t, c.setup))
		if c.output != "*" && r.Output != c.output || c.output == "*" && (len(r.Output) != commandOutput || !r.Truncated) || seen(r.Variables) != c.variables || r.Variables == nil {
			t.Errorf("%s\n%.200q %q %q", c.script, r.Output, seen(r.Variables), r.Errors)
		}
	}
	// Ohne Nachfrage bleibt alles, wie es war. Setzt das Skript einen eigenen „trap … EXIT“ und endet mit exit, kommt nichts.
	if r := command(testId, "bash", "knr=5", 10*time.Second, setupOf(t, `{"edition":"5"}`)); r.Variables != nil {
		t.Error(seen(r.Variables))
	}
	if r := command(testId, "bash", "trap 'echo eigen' EXIT; knr=5; exit 3", 10*time.Second, setupOf(t, wanted)); r.Variables != nil || r.Output != "eigen" || *r.ExitCode != 3 {
		t.Errorf("%+v", r)
	}
}

func TestVariablenPowerShell(t *testing.T) {
	if findPwsh() == "" {
		t.Skip("keine PowerShell 7")
	}
	for _, c := range []struct{ setup, script, variables string }{
		{`{"edition":"7","return":["KNR"]}`, "$knr='00123'; $x=1", "knr:text=00123"},
		{`{"edition":"7","return":["knr"]}`, "Set-StrictMode -Version Latest; $ErrorActionPreference='Stop'; $knr=5; exit 2", "knr:number=5"},
		{`{"edition":"7","return":["knr"]}`, "$knr=$true; throw 'x'", "knr:bool=true"},
		{`{"edition":"7","all":true}`, "$a=1,'zwei'; $ApiToken='abc'; $o=@{k=1}; $d=[datetime]'2026-12-31'; foreach ($i in 1..2) {}", "a:list=1|zwei ApiToken:secret= d:date=2026-12-31T00:00:00 i:number=2 o:object=k=1"},
	} {
		if r := command(testId, "powershell", c.script, 60*time.Second, setupOf(t, c.setup)); seen(r.Variables) != c.variables || r.Output != "" {
			t.Errorf("%s\n%q %q %q", c.script, r.Output, seen(r.Variables), r.Errors)
		}
	}
}
