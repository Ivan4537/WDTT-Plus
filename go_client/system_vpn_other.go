//go:build !windows

package main

import (
	"context"
	"fmt"
	"log"
	"os"
	"strings"

	"golang.zx2c4.com/wireguard/conn"
)

// Preserve Android's existing configuration delivery exactly. Only Windows
// consumes the configuration inside the transport process.
func runPlatformVPN(_ context.Context, finalConf, _ string, _ conn.Bind, _ ...*Stats) error {
	fmt.Println()
	fmt.Println("╔══════════════ WireGuard Конфиг ══════════════╗")
	for _, line := range strings.Split(finalConf, "\n") {
		fmt.Printf("║ %-44s ║\n", line)
	}
	fmt.Println("╚══════════════════════════════════════════════╝")
	if err := os.WriteFile("wg-turn.conf", []byte(finalConf+"\n"), 0600); err != nil {
		log.Printf("[КОНФИГ] Ошибка сохранения: %v", err)
	} else {
		log.Println("[КОНФИГ] Сохранён в wg-turn.conf")
	}
	return nil
}

func platformVPNCapability() string { return "" }
