package main

// Funktionen der Linux-Fassung. Sie laufen auch auf NAS und OpenWrt: Fehlt dort ein Programm, tut die Funktion still nichts.
import (
	_ "bastion-agent/unix/discovery"
	_ "bastion-agent/unix/speed"
)
