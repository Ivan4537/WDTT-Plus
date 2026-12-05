package main

import (
	"errors"
	"fmt"
	"math/bits"
	"os"
)

var clientVersion = "21"
var sourceRevision = "development"

// This opt-in probe never opens a socket or reads startup secrets. The legacy
// Android stdin/stdout protocol is unchanged.
func printRuntimeInfo() bool {
	if len(os.Args) != 2 || os.Args[1] != "-runtime-info" {
		return false
	}
	fmt.Println(runtimeInfoLine())
	return true
}

func runtimeInfoLine() string {
	return fmt.Sprintf("WDTT_RUNTIME_V1|%s|%s|startup=1|proxy=1%s", clientVersion, sourceRevision, platformVPNCapability())
}

func underlayIPv4Option(index uint32) (uint32, error) {
	// Windows IF_INDEX is 24 bits. Never allow index zero (system route fallback).
	if index == 0 || index > 0xffffff {
		return 0, errors.New("underlay IPv4 interface unavailable")
	}
	return bits.ReverseBytes32(index), nil
}
