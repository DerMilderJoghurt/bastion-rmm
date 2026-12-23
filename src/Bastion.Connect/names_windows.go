package main

import (
	"fmt"
	"net"
	"net/netip"
	"slices"
	"strings"
	"unsafe"

	"golang.org/x/sys/windows"
	"golang.org/x/sys/windows/registry"
	"golang.zx2c4.com/wireguard/tun"
)

// Windows schickt Anfragen für einzelne Domänen über die „Richtlinientabelle für die Namensauflösung“ an einen bestimmten
// Server. Die Regeln sind flüchtig, ein Neustart entfernt sie auch dann, wenn dieses Programm dazu nicht mehr kam.
const (
	policyKey = `SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig`
	localKey  = `SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig`
)

var (
	advapi32            = windows.NewLazySystemDLL("advapi32.dll")
	procRegCreateKeyEx  = advapi32.NewProc("RegCreateKeyExW")
	userenv             = windows.NewLazySystemDLL("userenv.dll")
	procRefreshPolicyEx = userenv.NewProc("RefreshPolicyEx")
	dnsapi              = windows.NewLazySystemDLL("dnsapi.dll")
	procFlushCache      = dnsapi.NewProc("DnsFlushResolverCache")
)

func ruleName(slot int) string { return fmt.Sprintf("{7B1F3C52-4E0A-4D7E-B05D-0000000000%02X}", slot) }

// ruleBase: Gibt es Regeln aus einer Gruppenrichtlinie, beachtet Windows nur noch die dort.
func ruleBase() (path string, policy bool) {
	if k, err := registry.OpenKey(registry.LOCAL_MACHINE, policyKey, registry.READ); err == nil {
		k.Close()
		return policyKey, true
	}
	return localKey, false
}

func useNames(_ tun.Device, slot int, server netip.Addr, domains []string) ([]string, func()) {
	nothing := func() {}
	base, policy := ruleBase()
	var taken []string
	ifaces, _ := net.Interfaces()
	for other := range maxVPNs {
		if other == slot || !slotTaken(ifaces, other) { // auch was ein abgestürztes VPN hinterlassen hat
			dropRule(other)
			continue
		}
		if k, err := registry.OpenKey(registry.LOCAL_MACHINE, base+`\`+ruleName(other), registry.QUERY_VALUE); err == nil {
			names, _, _ := k.GetStringsValue("Name")
			taken = append(taken, names...)
			k.Close()
		}
	}
	var names, used []string
	for _, d := range domains {
		// Mit Punkt davor gilt die Regel für alles unterhalb der Domäne, ohne für den Namen selbst.
		if !slices.Contains(taken, "."+d) { // sonst gilt das zuerst geöffnete VPN
			names, used = append(names, "."+d, d), append(used, d)
		}
	}
	if len(used) == 0 {
		return nil, nothing
	}
	if err := writeRule(base, slot, names, server); err != nil {
		dropRule(slot)
		return nil, nothing
	}
	reloadNames(policy)
	return used, func() {
		dropRule(slot)
		reloadNames(policy)
	}
}

func writeRule(base string, slot int, names []string, server netip.Addr) error {
	parent, _, err := registry.CreateKey(registry.LOCAL_MACHINE, base, registry.CREATE_SUB_KEY)
	if err != nil {
		return err
	}
	defer parent.Close()
	key, err := createVolatile(parent, ruleName(slot))
	if err != nil {
		return err
	}
	defer key.Close()
	for _, err := range []error{
		key.SetStringsValue("Name", names),
		key.SetStringValue("GenericDNSServers", server.String()),
		key.SetDWordValue("ConfigOptions", 8), // nur der DNS-Server ist festgelegt
		key.SetDWordValue("Version", 2),
		key.SetStringValue("Comment", strings.TrimSpace(adapterLabel(slot))),
	} {
		if err != nil {
			return err
		}
	}
	return nil
}

func createVolatile(parent registry.Key, name string) (registry.Key, error) {
	path, err := windows.UTF16PtrFromString(name)
	if err != nil {
		return 0, err
	}
	var key windows.Handle
	const volatile = 1
	r, _, _ := procRegCreateKeyEx.Call(uintptr(parent), uintptr(unsafe.Pointer(path)), 0, 0, volatile, registry.WRITE, 0, uintptr(unsafe.Pointer(&key)), 0)
	if r != 0 {
		return 0, windows.Errno(r)
	}
	return registry.Key(key), nil
}

func dropRule(slot int) {
	for _, base := range []string{localKey, policyKey} {
		_ = registry.DeleteKey(registry.LOCAL_MACHINE, base+`\`+ruleName(slot))
	}
}

// reloadNames sagt dem DNS-Client, dass sich die Regeln geändert haben.
func reloadNames(policy bool) {
	if policy {
		const force = 1
		_, _, _ = procRefreshPolicyEx.Call(1, force)
	}
	manager, err := windows.OpenSCManager(nil, nil, windows.SC_MANAGER_CONNECT)
	if err == nil {
		defer windows.CloseServiceHandle(manager)
		name, _ := windows.UTF16PtrFromString("Dnscache")
		if service, err := windows.OpenService(manager, name, windows.SERVICE_PAUSE_CONTINUE); err == nil {
			var status windows.SERVICE_STATUS
			_ = windows.ControlService(service, windows.SERVICE_CONTROL_PARAMCHANGE, &status)
			_ = windows.CloseServiceHandle(service)
		}
	}
	_, _, _ = procFlushCache.Call()
}
