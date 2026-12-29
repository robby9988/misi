// Command gateway is the opt-in LiveShare transport.
// A single process owns all registrations supplied by its Host over stdio.

//go:debug fips140=off

package main

import (
	"bufio"
	"context"
	"crypto/x509"
	"encoding/binary"
	"io"
	"os"
	"sync"
	"time"
)

func main() {
	input, err := commandInput()
	if err != nil || !run(input, os.Stdout) {
		// IPC and network payloads may contain credentials.
		os.Stderr.WriteString("LiveShare local gateway stopped after transport failure\n")
		os.Exit(1)
	}
	input.Close()
}

type registrations struct {
	ctx     context.Context
	out     *output
	writes  budget
	roots   *x509.CertPool
	highest uint32
	mu      sync.Mutex
	slots   map[uint32]*share
}

// The reader routes a command straight into the addressed socket's queue.
// Only fatal IPC cancellation can race the reader during teardown.
func (g *registrations) dispatch(p packet) bool {
	g.mu.Lock()
	defer g.mu.Unlock()
	if g.ctx.Err() != nil {
		return false
	}
	switch p.op {
	case trustRoots:
		if g.roots != nil || g.highest != 0 {
			return false
		}
		g.roots = x509.NewCertPool()
		return g.roots.AppendCertsFromPEM(p.payload)
	case add:
		if len(g.slots) >= maxShares || p.slot <= g.highest {
			return false
		}
		g.highest = p.slot
		g.slots[p.slot] = startShare(g.ctx, p.slot, g.out, &g.writes, g.roots)
	case remove:
		if s := g.slots[p.slot]; s != nil {
			s.stop()
			<-s.done
			delete(g.slots, p.slot)
		}
	default:
		if s := g.slots[p.slot]; s != nil {
			s.route(p)
		}
	}
	return true
}

func (g *registrations) stop() {
	g.mu.Lock()
	defer g.mu.Unlock()
	for _, s := range g.slots {
		s.stop()
	}
	for _, s := range g.slots {
		<-s.done
	}
}

func (g *registrations) readCommands(r io.Reader) {
	input := bufio.NewReaderSize(r, 32<<10)
	for g.ctx.Err() == nil {
		// Idle time is unbounded. Only an incomplete packet has a deadline.
		if _, err := input.Peek(1); err != nil {
			if err != io.EOF {
				g.out.abort()
			}
			return
		}
		// A complete packet in the buffered reader cannot stall.
		var deadline *time.Timer
		buf, _ := input.Peek(input.Buffered())
		if len(buf) < headerSize || binary.BigEndian.Uint32(buf) > uint32(len(buf)) {
			deadline = time.AfterFunc(ipcTimeout, g.out.abort)
		}
		p, err := readPacket(input)
		if deadline != nil {
			deadline.Stop()
		}
		if p.op == shutdown && err == nil {
			return
		}
		if err != nil || !g.dispatch(p) {
			g.out.abort()
			return
		}
	}
}

func run(r io.Reader, w io.Writer) bool {
	ctx, abort := context.WithCancel(context.Background())
	defer abort()
	out := output{queue: make(chan packet, 512), abort: abort}
	written := make(chan struct{})
	go func() {
		defer close(written)
		out.write(w)
	}()
	out.send(packet{op: ready})
	g := registrations{ctx: ctx, out: &out, slots: make(map[uint32]*share)}
	done := make(chan struct{})
	go func() {
		defer close(done)
		g.readCommands(r)
	}()
	select {
	case <-done:
	case <-ctx.Done():
	}
	g.stop()
	close(out.queue)
	select {
	case <-written:
		return ctx.Err() == nil
	case <-ctx.Done():
		// An OS pipe may not support deadlines. Process exit releases the
		// blocked descriptor after all sockets and share goroutines have ended.
		return false
	}
}
