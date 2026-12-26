//go:build unix && !linux

package checks

// noexecFlag heißt in statfs: Programme von diesem Laufwerk sind gesperrt (MNT_NOEXEC).
const noexecFlag = 0x4
