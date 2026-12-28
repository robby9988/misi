// The local Host adapter owns protocol parsing and request identity. The child
// transports bounded UTF-8 frames for one (registration, connection) at a time.
package main

import (
	"encoding/binary"
	"errors"
	"io"
	"sync/atomic"
	"time"
)

const (
	ipcVersion = 6
	headerSize = 14 // length (including header), version, opcode, slot, connection
	maxPacket  = 1 << 20
	maxMessage = maxPacket - headerSize
	maxDial    = 16 << 10
	maxShares  = 256
	maxQueued  = 16 << 20
	ipcTimeout = 5 * time.Second
)

type opcode byte

const (
	add opcode = iota + 1
	remove
	dial
	deliver
	disconnect
	shutdown
	awaitWrite
	trustRoots
	deliverPolls
)

const (
	ready opcode = iota + 10
	wantDial
	opened
	frame
	failed
	closed
	terminal
	written
	armBatch
	batchReady
)

type packet struct {
	op          opcode
	slot, epoch uint32
	payload     []byte
}

func (p packet) size() int64 { return int64(headerSize + len(p.payload)) }

func (p packet) appendTo(dst []byte) []byte {
	size := int(p.size())
	if cap(dst) < size {
		dst = make([]byte, size)
	} else {
		dst = dst[:size]
	}
	binary.BigEndian.PutUint32(dst, uint32(size))
	dst[4], dst[5] = ipcVersion, byte(p.op)
	binary.BigEndian.PutUint32(dst[6:], p.slot)
	binary.BigEndian.PutUint32(dst[10:], p.epoch)
	copy(dst[headerSize:], p.payload)
	return dst
}

func (p packet) encode() []byte { return p.appendTo(nil) }

var errPacket = errors.New("invalid gateway IPC packet")

func readPacket(r io.Reader) (packet, error) {
	var buf [headerSize]byte
	if _, err := io.ReadFull(r, buf[:]); err != nil {
		return packet{}, err
	}
	n := binary.BigEndian.Uint32(buf[:])
	if n < headerSize || n > maxPacket || buf[4] != ipcVersion {
		return packet{}, errPacket
	}
	p := packet{
		op: opcode(buf[5]), slot: binary.BigEndian.Uint32(buf[6:]),
		epoch: binary.BigEndian.Uint32(buf[10:]),
	}
	valid := p.slot != 0
	switch p.op {
	case add, remove:
		valid = valid && p.epoch == 0 && n == headerSize
	case shutdown:
		valid = p.slot == 0 && p.epoch == 0 && n == headerSize
	case trustRoots:
		valid = p.slot == 0 && p.epoch == 0 && n > headerSize
	case dial:
		valid = valid && p.epoch != 0 && n > headerSize && n <= maxDial
	case deliver, deliverPolls:
		valid = valid && p.epoch != 0 && n > headerSize
	case disconnect, awaitWrite:
		valid = valid && p.epoch != 0 && n == headerSize
	case armBatch:
		valid = valid && p.epoch != 0 && n == headerSize+1
	default:
		valid = false
	}
	if !valid {
		return packet{}, errPacket
	}
	p.payload = make([]byte, n-headerSize)
	if _, err := io.ReadFull(r, p.payload); err != nil {
		return packet{}, io.ErrUnexpectedEOF
	}
	if p.op == armBatch && p.payload[0] == 0 {
		return packet{}, errPacket
	}
	return p, nil
}

// Count the packet in the writer's hands until the write settles.
type budget struct {
	bytes atomic.Int64
}

func (b *budget) reserve(p packet) bool {
	if p.size() > maxPacket {
		return false
	}
	if b.bytes.Add(p.size()) > maxQueued {
		b.release(p)
		return false
	}
	return true
}

func (b *budget) release(p packet) { b.bytes.Add(-p.size()) }

// A blocked Host invalidates the entire channel: dropping an individual event
// could leave the Host using revoked authority after an unseen disconnect.
type output struct {
	queue  chan packet
	budget budget
	abort  func()
	// The writer goroutine reuses one frame buffer across packets to avoid
	// per-packet allocations on the Host pipe.
	scratch []byte
}

func (o *output) send(p packet) {
	if o.budget.reserve(p) {
		select {
		case o.queue <- p:
			return
		default:
			o.budget.release(p)
		}
	}
	o.abort()
}

func (o *output) write(w io.Writer) {
	var deadline *time.Timer
	for p := range o.queue {
		if deadline == nil {
			deadline = time.AfterFunc(ipcTimeout, o.abort)
		} else {
			deadline.Reset(ipcTimeout)
		}
		o.scratch = p.appendTo(o.scratch)
		n, err := w.Write(o.scratch)
		if cap(o.scratch) > 64<<10 {
			o.scratch = nil
		}
		expired := !deadline.Stop()
		o.budget.release(p)
		if expired || err != nil || int64(n) != p.size() {
			o.abort()
			return
		}
	}
}
