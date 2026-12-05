package main

import (
	"encoding/binary"
	"testing"
)

func TestUnderlayInterfaceEncoding(t *testing.T) {
	for _, index := range []uint32{1, 12, 65536, 0xffffff} {
		option, err := underlayIPv4Option(index)
		if err != nil {
			t.Fatal(err)
		}
		var raw [4]byte
		binary.LittleEndian.PutUint32(raw[:], option)
		if binary.BigEndian.Uint32(raw[:]) != index {
			t.Fatalf("interface %d has wrong network byte order", index)
		}
	}
	for _, index := range []uint32{0, 0x1000000, 0xffffffff} {
		if _, err := underlayIPv4Option(index); err == nil {
			t.Fatalf("unsafe interface accepted: %d", index)
		}
	}
}
