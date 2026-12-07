//go:build !windows

package main

import "log"

// fatal reports an unrecoverable error.
func fatal(err error) { log.Fatal(err) }
