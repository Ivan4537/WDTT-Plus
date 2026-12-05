//go:build !linux

package main

import "errors"

func lockServerManagementFile(path string) (func(), error) {
	return nil, errors.New("managed server operations require Linux flock")
}
