package main

import (
	"bytes"
	"context"
	"encoding/binary"
	"io"
	"testing"
	"testing/iotest"
	"testing/synctest"
	"time"
)

func TestPacketLimits(t *testing.T) {
	for _, length := range []int{1, maxMessage} {
		p := packet{op: deliver, slot: 1, epoch: 9, payload: bytes.Repeat([]byte{'a'}, length)}
		got, err := readPacket(iotest.OneByteReader(bytes.NewReader(p.encode())))
		if err != nil || got.op != p.op || got.slot != 1 || got.epoch != 9 || !bytes.Equal(p.payload, got.payload) {
			t.Fatalf("read %d bytes: %v", length, err)
		}
	}
	base := packet{op: deliver, slot: 1, epoch: 1, payload: []byte("界")}.encode()
	for _, p := range []packet{
		{op: ready}, {op: add}, {op: remove, slot: 1, epoch: 2}, {op: dial, slot: 1, epoch: 2, payload: make([]byte, maxDial)},
		{op: shutdown, slot: 1}, {op: disconnect, slot: 1}, {op: deliver, slot: 1, epoch: 1},
	} {
		if _, err := readPacket(bytes.NewReader(p.encode())); err == nil {
			t.Fatalf("accepted opcode %d", p.op)
		}
	}
	for _, n := range []uint32{0, headerSize - 1, maxPacket + 1, ^uint32(0)} {
		raw := bytes.Clone(base)
		binary.BigEndian.PutUint32(raw, n)
		if _, err := readPacket(bytes.NewReader(raw)); err != errPacket {
			t.Fatalf("accepted size %d", n)
		}
	}
	for i := 1; i < len(base); i++ {
		if run(bytes.NewReader(base[:i]), io.Discard) {
			t.Fatalf("accepted prefix %d", i)
		}
	}
	base[4]++
	if run(bytes.NewReader(base), io.Discard) {
		t.Fatal("accepted wrong IPC version")
	}
}

func TestShutdownAndLostHost(t *testing.T) {
	reg := packet{op: add, slot: 1}.encode()
	for _, end := range [][]byte{nil, packet{op: shutdown}.encode()} {
		var out bytes.Buffer
		if !run(bytes.NewReader(append(bytes.Clone(reg), end...)), &out) {
			t.Fatal("failed clean stop")
		}
		if !bytes.HasPrefix(out.Bytes(), packet{op: ready}.encode()) {
			t.Fatal("missing ready")
		}
	}
	if run(bytes.NewReader(append(reg, reg...)), io.Discard) {
		t.Fatal("accepted reused registration slot")
	}
}

func TestStalledIPC(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		reader, writer := io.Pipe()
		defer reader.Close()
		defer writer.Close()
		stopped := make(chan bool, 1)
		go func() { stopped <- run(reader, io.Discard) }()
		if _, err := writer.Write([]byte{0}); err != nil {
			t.Fatal(err)
		}
		time.Sleep(ipcTimeout)
		if <-stopped {
			t.Fatal("accepted stalled packet")
		}
	})
	synctest.Test(t, func(t *testing.T) {
		reader, writer := io.Pipe()
		defer writer.Close()
		defer reader.Close()
		if run(bytes.NewReader(nil), writer) {
			t.Fatal("blocked Host output succeeded")
		}
	})
}

func TestQueueBudgets(t *testing.T) {
	var b budget
	p := packet{payload: make([]byte, maxMessage)}
	for range maxQueued / maxPacket {
		if !b.reserve(p) {
			t.Fatal("rejected packet at exact limit")
		}
	}
	if b.reserve(packet{}) || b.bytes.Load() != maxQueued {
		t.Fatal("failed to charge full packet size")
	}
	for range maxQueued / maxPacket {
		b.release(p)
	}

	for _, size := range []int{1, maxMessage} {
		a := testAttempt(t.Context())
		s := share{writes: &b, current: a}
		p := packet{op: deliver, slot: 1, epoch: 2, payload: make([]byte, size)}
		s.route(p)
		if b.bytes.Load() != 0 {
			t.Fatal("accepted stale epoch")
		}
		p.epoch = 1
		for range maxPendingWrites {
			s.route(p)
		}
		if a.ctx.Err() != nil {
			t.Fatal("aborted at exact limit")
		}
		s.route(p)
		if a.ctx.Err() == nil {
			t.Fatal("overloaded socket survived")
		}
		s.finish(a)
		if b.bytes.Load() != 0 {
			t.Fatal("queue retained bytes")
		}
	}
	ctx, cancel := context.WithCancel(t.Context())
	defer cancel()
	out := output{queue: make(chan packet, 1), abort: cancel}
	out.send(packet{op: ready})
	out.send(packet{op: ready})
	if ctx.Err() == nil {
		t.Fatal("dropped lifecycle event without terminating")
	}
}
