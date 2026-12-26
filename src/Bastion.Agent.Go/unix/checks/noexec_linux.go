//go:build linux

package checks

// noexecFlag heißt in statfs: Programme von diesem Laufwerk sind gesperrt (ST_NOEXEC).
const noexecFlag = 0x8
