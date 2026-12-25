package main

import (
	"slices"
	"strings"
)

// VM, Container oder eigene Hardware. Die Namen stehen in VirtualKinds.cs. Ein Container teilt sich den Kern mit seinem Host und sieht dessen
// Hersteller und Seriennummer, daran ist er also nicht zu erkennen.

func isContainer(kind string) bool {
	return slices.Contains([]string{"lxc", "docker", "podman", "openvz", "nspawn", "container"}, kind)
}

func hardwareKind(maker, model string) string {
	text := strings.ToLower(strings.TrimSpace(maker) + " " + strings.TrimSpace(model))
	for _, m := range [][2]string{{"virtualbox", "virtualbox"}, {"innotek", "virtualbox"}, {"vmware", "vmware"}, {"parallels", "parallels"}, {"bhyve", "bhyve"}, {"xen", "xen"}, {"hvm domu", "xen"},
		{"qemu", "kvm"}, {"kvm", "kvm"}, {"bochs", "kvm"}, {"openstack", "kvm"}, {"cloud hypervisor", "kvm"}, {"microsoft corporation virtual machine", "hyperv"}, {"virtual machine", "vm"}} {
		if strings.Contains(text, m[0]) {
			return m[1]
		}
	}
	return ""
}

// linuxVirtualKind entscheidet wie LinuxVirtualization.cs im .NET-Agent.
func linuxVirtualKind(read func(string) string, exists func(string) bool) string {
	name := strings.TrimSpace(read("/run/systemd/container"))
	for _, v := range strings.Split(read("/proc/1/environ"), "\x00") {
		if kind, ok := strings.CutPrefix(v, "container="); ok && name == "" {
			name = strings.TrimSpace(kind)
		}
	}
	switch name = strings.ToLower(name); {
	case name == "lxc", name == "lxc-libvirt":
		return "lxc"
	case name == "podman", name == "oci":
		return "podman"
	case name == "systemd-nspawn":
		return "nspawn"
	case name == "docker", name == "openvz", name == "wsl":
		return name
	case name != "":
		return "container"
	case exists("/.dockerenv"):
		return "docker"
	case exists("/run/.containerenv"):
		return "podman"
	case exists("/proc/vz") && !exists("/proc/bc"):
		return "openvz"
	case strings.Contains(strings.ToLower(read("/proc/sys/kernel/osrelease")), "microsoft"):
		return "wsl"
	}
	maker, model := strings.TrimSpace(read("/sys/class/dmi/id/sys_vendor")), strings.TrimSpace(read("/sys/class/dmi/id/product_name"))
	if kind := hardwareKind(maker, model); kind != "" {
		return kind
	}
	if strings.Contains(read("/proc/xen/capabilities"), "control_d") {
		return "none" // Dom0 steuert die Hardware
	}
	if strings.TrimSpace(read("/sys/hypervisor/type")) == "xen" {
		return "xen"
	}
	for _, line := range strings.Split(read("/proc/cpuinfo"), "\n") {
		if strings.HasPrefix(line, "flags") {
			if slices.Contains(strings.Fields(line), "hypervisor") {
				return "vm"
			}
			return "none"
		}
	}
	if maker+model != "" {
		return "none"
	}
	return "" // ARM und MIPS verraten es nicht
}

func bsdVirtualKind(jailed bool, guest, maker, model string) string {
	if jailed {
		return "container"
	}
	switch guest {
	case "none", "bhyve", "xen", "vmware", "kvm", "parallels":
		return guest
	case "hv":
		return "hyperv"
	case "vbox":
		return "virtualbox"
	case "":
		return hardwareKind(maker, model)
	}
	if kind := hardwareKind(maker, model); kind != "" {
		return kind
	}
	return "vm"
}
