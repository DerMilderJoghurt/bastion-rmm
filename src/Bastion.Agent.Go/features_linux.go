package main

// Funktionen der Linux-Fassung. Sie laufen auch auf NAS und OpenWrt: Fehlt dort ein Programm, tut die Funktion still nichts.
import (
	_ "bastion-agent/unix/areas"
	_ "bastion-agent/unix/autostart"
	_ "bastion-agent/unix/basics"
	_ "bastion-agent/unix/checks"
	_ "bastion-agent/unix/discovery"
	_ "bastion-agent/unix/firewall"
	_ "bastion-agent/unix/homeassistant"
	_ "bastion-agent/unix/people"
	_ "bastion-agent/unix/pkgs"
	_ "bastion-agent/unix/rustdesk"
	_ "bastion-agent/unix/services"
	_ "bastion-agent/unix/speed"
	_ "bastion-agent/unix/srv"
	_ "bastion-agent/unix/virt"
	_ "bastion-agent/unix/vuln"
	_ "bastion-agent/unix/window"
)
