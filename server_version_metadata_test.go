package main

import (
	"strings"
	"testing"
)

func TestClientConfigCarriesOptionalServerVersionWithoutChangingSettings(t *testing.T) {
	config := buildClientConfig("public-test", "private-test", "10.66.66.2", "9000")
	if !strings.HasPrefix(config, "# WDTT_SERVER_VERSION="+wdttServerVersion+"\n[Interface]\n") {
		t.Fatal("server version comment missing")
	}
	for _, expected := range []string{"PrivateKey = private-test", "PublicKey = public-test", "Address = 10.66.66.2/32", "Endpoint = 127.0.0.1:9000", "AllowedIPs = 0.0.0.0/0"} {
		if !strings.Contains(config, expected) {
			t.Fatal("legacy connection settings changed")
		}
	}
	if strings.Count(config, "# WDTT_SERVER_VERSION=") != 1 {
		t.Fatal("ambiguous server metadata")
	}
}
