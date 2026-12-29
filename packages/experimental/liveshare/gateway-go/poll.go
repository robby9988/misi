package main

import (
	"context"
	"encoding/binary"
	"encoding/json"
	"strconv"
	"time"
	"unicode/utf8"

	"github.com/coder/websocket"
)

// Each recipient already has its own authorized answer. Only byte-identical
// answers on the same socket can share a body on the Host pipe.
const (
	maxPollReplies = 256
	maxPollBytes   = 2 << 20
	maxRelayID     = 1<<53 - 1
)

// A poll packet contains a count, HTTP status (both uint16), uint64 Relay
// ids and the optional JSON body. The Relay still gets one frame per id.
type pollBatch []byte

// A socket shares one short collection window across all ready streams.
// The mutex orders expiry against removal so a late timer cannot publish
// to a replacement socket or a closed Host pipe.
func (s *share) armBatch(a *attempt, window time.Duration) {
	if a.batchTimer != nil {
		return
	}
	a.batchTimer = time.AfterFunc(window, func() {
		s.mu.Lock()
		defer s.mu.Unlock()
		if s.current == a && a.ctx.Err() == nil {
			a.batchTimer = nil
			s.emit(a, batchReady, nil)
		}
	})
}

func (b pollBatch) count() int      { return int(binary.BigEndian.Uint16(b)) }
func (b pollBatch) status() uint64  { return uint64(binary.BigEndian.Uint16(b[2:])) }
func (b pollBatch) id(i int) uint64 { return binary.BigEndian.Uint64(b[4+8*i:]) }
func (b pollBatch) body() []byte    { return b[4+8*b.count():] }

func (b pollBatch) valid() bool {
	if len(b) < 4 || b.count() == 0 || b.count() > maxPollReplies || b.status() < 100 || b.status() > 599 {
		return false
	}
	if 4+8*b.count() > len(b) {
		return false
	}
	var largest uint64
	for i := range b.count() {
		id := b.id(i)
		if id == 0 || id > maxRelayID {
			return false
		}
		largest = max(largest, id)
	}
	body := b.body()
	var header [80]byte
	size := len(b.prefix(header[:0], largest)) + len(body) + 1
	return size <= maxMessage && (len(body) == 0 || utf8.Valid(body) && json.Valid(body))
}

func (b pollBatch) prefix(dst []byte, id uint64) []byte {
	dst = append(dst, `{"type":"share-rpc-res","id":`...)
	dst = strconv.AppendUint(dst, id, 10)
	dst = append(dst, `,"status":`...)
	dst = strconv.AppendUint(dst, b.status(), 10)
	if len(b.body()) != 0 {
		dst = append(dst, `,"body":`...)
	}
	return dst
}

// One writer and one deadline cover the whole batch. Recycle the frame
// buffer only after the previous synchronous WebSocket write completed.
func (c *relaySocket) sendPolls(ctx context.Context, batch pollBatch) error {
	ctx, cancel := context.WithTimeout(ctx, writeWait)
	defer cancel()
	body := batch.body()
	buf := c.pollBuf[:0]
	if cap(buf) < len(body)+80 {
		buf = make([]byte, 0, len(body)+80)
	}
	c.pollBuf = buf
	for i := range batch.count() {
		buf = batch.prefix(buf[:0], batch.id(i))
		buf = append(buf, body...)
		buf = append(buf, '}')
		if err := c.Write(ctx, websocket.MessageText, buf); err != nil {
			c.pollBuf = buf
			return err
		}
	}
	c.pollBuf = buf
	return nil
}
