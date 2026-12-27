//go:build !windows

package main

import "os"

func commandInput() (*os.File, error) { return os.Stdin, nil }
