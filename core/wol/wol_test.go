package wol

import (
	"bytes"
	"testing"
)

func TestBuildMagicPacket(t *testing.T) {
	hw, err := ParseMAC("aa-bb-cc-dd-ee-ff")
	if err != nil {
		t.Fatalf("ParseMAC failed: %v", err)
	}
	pkt, err := BuildMagicPacket(hw)
	if err != nil {
		t.Fatalf("BuildMagicPacket failed: %v", err)
	}
	if len(pkt) != 102 {
		t.Fatalf("expected 102 bytes, got %d", len(pkt))
	}
	if !bytes.Equal(pkt[:6], []byte{0xff, 0xff, 0xff, 0xff, 0xff, 0xff}) {
		t.Fatalf("invalid header")
	}
	for i := 0; i < 16; i++ {
		if !bytes.Equal(pkt[6+i*6:6+(i+1)*6], hw) {
			t.Fatalf("mismatch at repetition %d", i)
		}
	}
}
