// Windows standard input is initially opened by Go in blocking mode. A
// duplicate lets os.NewFile detect the Host's overlapped pipe and register
// it with the runtime poller before the first read.
package main

import (
	"os"
	"syscall"
)

func commandInput() (*os.File, error) {
	process, err := syscall.GetCurrentProcess()
	if err != nil {
		return nil, err
	}
	var handle syscall.Handle
	if err := syscall.DuplicateHandle(process, syscall.Stdin, process, &handle, 0, false, syscall.DUPLICATE_SAME_ACCESS); err != nil {
		return nil, err
	}
	return os.NewFile(uintptr(handle), "gateway input"), nil
}
