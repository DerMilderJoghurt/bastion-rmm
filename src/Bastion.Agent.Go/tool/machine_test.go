package tool

import "testing"

func TestMachineID(t *testing.T) {
	const uuid, other = "4c4c4544-0051-3510-8052-b7c04f4e3832", "0b1c2d3e4f5061728394a5b6c7d8e9f0"
	derived := machineID("", "lxc", other+"\n")
	if len(derived) != 36 || derived == machineID("", "lxc", "1"+other[1:]) || derived != machineID("", "", other) {
		t.Errorf("abgeleitet: %q", derived)
	}
	for _, c := range []struct{ uuid, kind, installed, want string }{
		{uuid, "kvm", other, uuid},
		{"03000200-0400-0500-0006-000700080009", "", other, derived},
		{"FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", "", other, derived},
		{"", "docker", other, ""},
		{"", "podman", other, ""},
		{"", "", "", ""},
		{"", "", "uninitialized", ""},
	} {
		if got := machineID(c.uuid, c.kind, c.installed); got != c.want {
			t.Errorf("%+v: %q", c, got)
		}
	}
}
