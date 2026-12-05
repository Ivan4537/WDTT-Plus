//go:build !windows

package main

import "os"

func createPrivateTemp(dir string) (*os.File, error) { return os.CreateTemp(dir, ".rt-masque-*.tmp") }
