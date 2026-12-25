package main

// Funktionen der FreeBSD-Fassung, also auch für OPNsense, pfSense und TrueNAS CORE.
import (
	_ "bastion-agent/unix/checks"
	_ "bastion-agent/unix/discovery"
	_ "bastion-agent/unix/speed"
)
