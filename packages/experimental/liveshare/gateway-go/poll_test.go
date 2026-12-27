package main

import (
	"bytes"
	"encoding/binary"
	"testing"
	"testing/synctest"
	"time"
)

func pollPacket(count int, body []byte) packet {
	payload := make([]byte, 4+8*count+len(body))
	binary.BigEndian.PutUint16(payload, uint16(count))
	binary.BigEndian.PutUint16(payload[2:], 200)
	for i := range count {
		binary.BigEndian.PutUint64(payload[4+8*i:], uint64(i+1))
	}
	copy(payload[4+8*count:], body)
	return packet{op: deliverPolls, slot: 1, epoch: 1, payload: payload}
}

func TestPollEnvelope(t *testing.T) {
	packet := pollPacket(2, []byte(`{"values":["界"]}`))
	binary.BigEndian.PutUint64(packet.payload[12:], maxRelayID)
	batch := pollBatch(packet.payload)
	if !batch.valid() {
		t.Fatal("rejected maximum Relay id")
	}
	got := append(batch.prefix(nil, batch.id(1)), batch.body()...)
	if string(append(got, '}')) != `{"type":"share-rpc-res","id":9007199254740991,"status":200,"body":{"values":["界"]}}` {
		t.Fatal("incorrect expanded frame")
	}
	for i := 0; i < 20; i++ {
		if batch[:i].valid() {
			t.Fatalf("accepted prefix length %d", i)
		}
	}
	if !batch[:20].valid() {
		t.Fatal("missing body must remain distinct from null")
	}
	for _, id := range []uint64{0, maxRelayID + 1} {
		binary.BigEndian.PutUint64(batch[12:], id)
		if batch.valid() {
			t.Fatalf("accepted id %d", id)
		}
	}
	for _, status := range []uint16{99, 600} {
		data := pollBatch(pollPacket(1, nil).payload)
		binary.BigEndian.PutUint16(data[2:], status)
		if data.valid() {
			t.Fatalf("accepted status %d", status)
		}
	}
	for _, data := range [][]byte{
		pollPacket(0, nil).payload,
		pollPacket(maxPollReplies+1, nil).payload,
		pollPacket(1, []byte{'"', 0xff, '"'}).payload,
		pollPacket(1, []byte("true,false")).payload,
	} {
		if pollBatch(data).valid() {
			t.Fatal("accepted malformed poll batch")
		}
	}
}

func TestPollWindow(t *testing.T) {
	template := pollBatch(pollPacket(1, []byte("0")).payload)
	size := maxMessage - len(template.prefix(nil, 1)) - 1
	body := bytes.Repeat([]byte{' '}, size)
	body[0] = '0'
	large := pollPacket(1, body)
	if !pollBatch(large.payload).valid() || pollBatch(pollPacket(1, append(body, ' ')).payload).valid() {
		t.Fatal("expanded frame size was not enforced")
	}
	for _, first := range []packet{pollPacket(maxPollReplies, nil), large} {
		a := testAttempt(t.Context())
		s := share{current: a, writes: &budget{}}
		stale := first
		stale.epoch++
		s.route(stale)
		if s.writes.bytes.Load() != 0 {
			t.Fatal("stale epoch consumed write budget")
		}
		s.route(first)
		if first.size() == large.size() {
			s.route(large)
		}
		s.route(packet{op: deliver, epoch: 1, payload: []byte("call")})
		if a.ctx.Err() != nil || a.unacknowledged != 1 {
			t.Fatal("polls consumed normal write credit")
		}
		s.route(pollPacket(1, bytes.Repeat([]byte{'1'}, 256)))
		if a.ctx.Err() == nil {
			t.Fatal("poll queue exceeded its budget")
		}
		s.finish(a)
		if s.writes.bytes.Load() != 0 {
			t.Fatal("leaked poll queue budget")
		}
	}
}

func TestBlockedPollBatch(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		s, a, relay, done := pipeSocket(t)
		defer relay.Close()
		p := pollPacket(3, []byte("null"))
		s.route(p)
		synctest.Wait()
		if a.pollReplies != 3 || a.unacknowledged != 0 || s.writes.bytes.Load() != p.size() {
			t.Fatal("missing in-flight batch or wrong credit")
		}
		start := time.Now()
		<-done
		if time.Since(start) != writeWait || s.writes.bytes.Load() != 0 {
			t.Fatal("blocked poll did not release the write queue on its deadline")
		}
	})
}

func TestSocketBatchDeadline(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		a := testAttempt(t.Context())
		out := output{queue: make(chan packet, 4), abort: func() { t.Error("unexpected abort") }}
		s := share{slot: 1, current: a, out: &out}
		p := packet{op: armBatch, slot: 1, epoch: 1, payload: []byte{4}}
		start := time.Now()
		s.route(p)
		time.Sleep(2 * time.Millisecond)
		s.route(p)
		ready := <-out.queue
		if ready.op != batchReady || ready.epoch != 1 || ready.slot != 1 || time.Since(start) != 4*time.Millisecond {
			t.Fatal("joining a window changed the deadline")
		}
		s.route(p)
		s.finish(a)
		time.Sleep(time.Second)
		if len(out.queue) != 0 {
			t.Fatal("timer survived socket removal")
		}
	})
	for _, payload := range [][]byte{nil, {0}, {1, 2}} {
		p := packet{op: armBatch, slot: 1, epoch: 1, payload: payload}
		if _, err := readPacket(bytes.NewReader(p.encode())); err != errPacket {
			t.Fatal("accepted invalid batch window")
		}
	}
}
