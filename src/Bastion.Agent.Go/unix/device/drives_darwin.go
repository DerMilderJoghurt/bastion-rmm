package device

import (
	"slices"
	"strings"

	"golang.org/x/sys/unix"

	"bastion-agent/unix/sys"
)

// Drives sind die Volumes des Macs.
func Drives() []Drive {
	list, seen := []Drive{}, map[[2]uint64]bool{}
	mounts := make([]unix.Statfs_t, 256)
	n, err := unix.Getfsstat(mounts, unix.MNT_NOWAIT)
	if err != nil {
		return list
	}
	for _, m := range mounts[:n] {
		path, format := unix.ByteSliceToString(m.Mntonname[:]), unix.ByteSliceToString(m.Fstypename[:])
		size := uint64(m.Bsize)
		// Die Systemvolumes unter /System/Volumes gehören zum Startvolume.
		if m.Flags&unix.MNT_LOCAL == 0 || !slices.Contains([]string{"apfs", "hfs", "exfat", "msdos", "ntfs"}, format) || m.Blocks*size < 512<<20 || strings.HasPrefix(path, "/System/Volumes") {
			continue
		}
		key := [2]uint64{m.Blocks * size, m.Bfree * size / (64 << 20)}
		if seen[key] || len(list) == 32 {
			continue
		}
		seen[key] = true
		list = append(list, Drive{Name: path, Format: sys.Ptr(format), TotalBytes: int64(m.Blocks * size), FreeBytes: int64(m.Bavail * size), IsSystem: path == "/"})
	}
	return list
}
