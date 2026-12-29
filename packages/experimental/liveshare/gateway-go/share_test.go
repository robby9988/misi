package main

import (
	"context"
	"crypto/sha1"
	"encoding/base64"
	"io"
	"net"
	"net/http"
	"sync"
	"testing"
	"testing/synctest"
	"time"
)

func testAttempt(parent context.Context) *attempt {
	ctx, cancel := context.WithCancel(parent)
	return &attempt{epoch: 1, ctx: ctx, abort: cancel, inbox: make(chan packet, maxPendingWrites+maxPollReplies)}
}

func TestRefusalAndBackoff(t *testing.T) {
	for _, status := range []int{401, 403, 404, 410, 426} {
		var retry schedule
		if retry.refused(status) != "refused" {
			t.Fatalf("retried %d", status)
		}
	}
	retry := schedule{delay: retryFirst}
	expected := 500 * time.Millisecond
	for i := 1; i < 20; i++ {
		if retry.refused(429) != "" || retry.next(stable-time.Nanosecond) != expected {
			t.Fatalf("attempt %d", i)
		}
		expected = min(3*time.Minute, 2*expected)
	}
	if retry.refused(503) != "attempts" || retry.next(30*time.Second) != 500*time.Millisecond {
		t.Fatal("retry limits")
	}
}

func TestRegistrationDeadlineAndRemoval(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		out := output{queue: make(chan packet, 8), abort: func() { t.Error("unexpected IPC failure") }}
		s := startShare(t.Context(), 1, &out, &budget{}, nil)
		defer s.stop()
		if (<-out.queue).op != wantDial {
			t.Fatal("missing first dial")
		}
		start := time.Now()
		<-s.done
		p := <-out.queue
		if time.Since(start) != time.Hour || p.op != terminal || string(p.payload) != "deadline" {
			t.Fatal("stalled dial")
		}
	})
	synctest.Test(t, func(t *testing.T) {
		out := output{queue: make(chan packet, 8), abort: func() { t.Error("unexpected IPC failure") }}
		s := startShare(t.Context(), 1, &out, &budget{}, nil)
		p := <-out.queue
		s.route(packet{op: dial, slot: 1, epoch: p.epoch, payload: []byte("{}")})
		if (<-out.queue).op != failed || (<-out.queue).op != closed {
			t.Fatal("missing transient failure")
		}
		s.stop()
		<-s.done
		if len(out.queue) != 0 {
			t.Fatal("retry after removal")
		}
	})
}

// Exercise the real WebSocket frame reader and writer with virtual time.
type upgrade struct{ net.Conn }

func (u upgrade) RoundTrip(req *http.Request) (*http.Response, error) {
	key := req.Header.Get("Sec-WebSocket-Key")
	sum := sha1.Sum([]byte(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
	header := http.Header{}
	header.Set("Connection", "Upgrade")
	header.Set("Upgrade", "websocket")
	header.Set("Sec-WebSocket-Accept", base64.StdEncoding.EncodeToString(sum[:]))
	return &http.Response{StatusCode: 101, Header: header, Body: u.Conn}, nil
}

func pipeSocket(t *testing.T) (*share, *attempt, net.Conn, <-chan struct{}) {
	c, relay := net.Pipe()
	wire := &relaySocket{peer: c}
	_, _, err := wire.dial(t.Context(), "ws://127.0.0.1:4321/", &http.Client{Transport: upgrade{c}}, nil)
	if err != nil {
		t.Fatal(err)
	}
	a := testAttempt(t.Context())
	out := output{queue: make(chan packet, 8), abort: func() { t.Error("unexpected IPC failure") }}
	s := &share{slot: 1, writes: &budget{}, out: &out, current: a}
	done := make(chan struct{})
	go func() {
		defer close(done)
		s.serve(t.Context(), a, wire)
		s.finish(a)
	}()
	synctest.Wait()
	return s, a, relay, done
}

func TestHeartbeats(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		s, _, relay, done := pipeSocket(t)
		defer relay.Close()
		readPing := func() {
			var data [7]byte
			if _, err := io.ReadFull(relay, data[:]); err != nil || data[0] != 0x89 || data[1] != 0x81 {
				t.Fatalf("missing masked ping: %v", err)
			}
			synctest.Wait()
		}
		for _, traffic := range [][]byte{{0x8a, 0}, {0x81, 2, '{', '}'}} {
			time.Sleep(heartbeat)
			readPing()
			time.Sleep(heartbeat)
			synctest.Wait()
			if _, err := relay.Write(traffic); err != nil {
				t.Fatalf("dropped at first miss: %v", err)
			}
			synctest.Wait()
		}
		if p := <-s.out.queue; p.op != frame || string(p.payload) != "{}" {
			t.Fatal("data did not reach Host")
		}
		time.Sleep(heartbeat)
		readPing()
		start := time.Now()
		<-done
		if time.Since(start) != 2*heartbeat {
			t.Fatal("missed heartbeat tolerance")
		}
	})
}

func TestStalledReader(t *testing.T) {
	for _, stop := range []bool{false, true} {
		synctest.Test(t, func(t *testing.T) {
			s, a, relay, done := pipeSocket(t)
			defer relay.Close()
			start := time.Now()
			s.route(packet{op: deliver, slot: 1, epoch: 1, payload: []byte("response")})
			synctest.Wait()
			if s.writes.bytes.Load() == 0 {
				t.Fatal("released in-flight bytes too early")
			}
			expected := writeWait
			if stop {
				a.abort()
				expected = 0
			}
			<-done
			if time.Since(start) != expected || s.writes.bytes.Load() != 0 {
				t.Fatal("blocked write did not settle")
			}
		})
	}
}

func TestLoopback(t *testing.T) {
	for _, uri := range []string{"wss://127.0.0.1:80", "ws://127.0.0.1", "ws://localhost:8000",
		"ws://127.0.0.1@other.invalid:8000", "ws://[::1]:8000", "ws://127.0.0.1:0"} {
		if _, err := (registration{URL: uri + "/__tunnel_gateway__", Bearer: "fixture"}).endpoint(false); err == nil {
			t.Fatal("accepted invalid endpoint")
		}
	}
}

func TestWriteCredit(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		s, a, relay, done := pipeSocket(t)
		defer relay.Close()
		s.route(packet{op: deliver, slot: 1, epoch: 1, payload: []byte("ok")})
		s.route(packet{op: awaitWrite, slot: 1, epoch: 1})
		time.Sleep(2500 * time.Millisecond)
		if len(s.out.queue) != 0 || s.writes.bytes.Load() == 0 {
			t.Fatal("credit before completed write")
		}
		var msg [8]byte
		if _, err := io.ReadFull(relay, msg[:]); err != nil {
			t.Fatal(err)
		}
		credit := <-s.out.queue
		if credit.op != written|1<<6 || credit.epoch != a.epoch || credit.slot != s.slot || s.writes.bytes.Load() != 0 {
			t.Fatal("missing credit")
		}
		a.abort()
		<-done
	})
}

func TestCreditOnNextFrameOrDemand(t *testing.T) {
	for _, demand := range []bool{false, true} {
		synctest.Test(t, func(t *testing.T) {
			s, a, relay, done := pipeSocket(t)
			defer relay.Close()
			for range 2 {
				s.route(packet{op: deliver, slot: 1, epoch: 1, payload: []byte("ok")})
				var msg [8]byte
				if _, err := io.ReadFull(relay, msg[:]); err != nil {
					t.Fatal(err)
				}
				synctest.Wait()
			}
			if len(s.out.queue) != 0 || s.writes.bytes.Load() != 0 {
				t.Fatal("expected deferred credit")
			}
			expected := frame
			if demand {
				expected = written
				s.route(packet{op: awaitWrite, slot: 1, epoch: 1})
			} else {
				if _, err := relay.Write([]byte{0x81, 2, '{', '}'}); err != nil {
					t.Fatal(err)
				}
			}
			if p := <-s.out.queue; p.op != expected|2<<6 {
				t.Fatal("lost completed writes")
			}
			s.route(packet{op: awaitWrite, slot: 1, epoch: 1})
			synctest.Wait()
			if len(s.out.queue) != 0 {
				t.Fatal("returned credit twice")
			}
			a.abort()
			<-done
		})
	}
}

func TestWindowIncludesBlockedWrite(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		s, a, relay, done := pipeSocket(t)
		defer relay.Close()
		p := packet{op: deliver, slot: 1, epoch: 1, payload: []byte("response")}
		s.route(p)
		synctest.Wait()
		s.route(p)
		if a.ctx.Err() != nil || s.writes.bytes.Load() != 2*p.size() {
			t.Fatal("rejected the second write")
		}
		started := time.Now()
		s.route(p)
		<-done
		if s.writes.bytes.Load() != 0 || time.Since(started) != 0 {
			t.Fatal("accepted a third write before acknowledgement")
		}
	})
}

// Arrange for an active socket write, a queued write and a reader to be
// outstanding before racing cancellation, late credit and connection loss.
func TestConcurrentSocketTeardown(t *testing.T) {
	synctest.Test(t, func(t *testing.T) {
		for range 100 {
			s, a, relay, done := pipeSocket(t)
			p := packet{op: deliver, slot: 1, epoch: a.epoch, payload: []byte("ok")}
			s.route(p)
			s.route(p)
			synctest.Wait()
			if s.writes.bytes.Load() != 2*p.size() {
				t.Fatal("missing active or queued write")
			}
			var actions sync.WaitGroup
			begin := make(chan struct{})
			actions.Go(func() {
				<-begin
				s.route(packet{op: awaitWrite, slot: 1, epoch: a.epoch})
				s.route(packet{op: disconnect, slot: 1, epoch: a.epoch})
			})
			actions.Go(func() {
				<-begin
				relay.Write([]byte{0x81, 2, '{', '}'})
				relay.Close()
			})
			actions.Go(func() {
				<-begin
				a.abort()
				s.route(p)
			})
			close(begin)
			actions.Wait()
			<-done
			s.route(p)
			if s.current != nil || len(a.inbox) != 0 || s.writes.bytes.Load() != 0 {
				t.Fatal("socket work survived teardown")
			}
		}
	})
}
