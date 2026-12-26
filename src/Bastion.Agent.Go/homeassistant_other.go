//go:build !linux

package main

func haDetails(*systemDetails) {}
func haDrives() []drive        { return nil }
