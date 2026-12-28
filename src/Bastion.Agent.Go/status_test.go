package main

import (
	"context"
	"testing"

	"bastion-agent/feature"
)

func TestStatusSectionCollectsHealthOnly(t *testing.T) {
	i := collectParts(context.Background(), false, true)
	if i.Health == nil || i.Details == nil && i.extraValues["details"] == nil || i.Software != nil || i.Snapshots != nil {
		t.Errorf("Zustand %v, Angaben %v, Software %v", i.Health, i.Details, i.Software)
	}
	if fields := feature.Health(); len(fields) > 0 && len(i.extraHealth) == 0 {
		t.Error("angemeldete Angaben zum Zustand fehlen:", fields)
	}
	if plain := collectInventory(context.Background(), false); len(plain.extraHealth) != 0 {
		t.Error("ohne Frage nach dem Zustand bleibt es beim Nötigsten")
	}
}
