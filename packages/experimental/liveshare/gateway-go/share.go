package main

import (
	"context"
	"crypto/tls"
	"crypto/x509"
	"errors"
	"strconv"
	"sync"
	"time"
)

// Keep the unadmitted window distinct from the short-lived socket backoff.
const (
	retryFirst       = 500 * time.Millisecond
	retryMax         = 3 * time.Minute
	stable           = 30 * time.Second
	maxFailures      = 20
	admissionWindow  = time.Hour
	heartbeat        = 25 * time.Second
	writeWait        = 5 * time.Second
	maxPendingWrites = 2
)

type schedule struct {
	delay    time.Duration
	failures int
	deadline time.Time
}

func (s *schedule) refused(status int) string {
	if status >= 300 && status < 400 {
		return "refused"
	}
	switch status {
	case 401, 403, 404, 410, 426:
		return "refused"
	}
	s.failures++
	if s.failures >= maxFailures {
		return "attempts"
	}
	return ""
}

func (s *schedule) next(lifetime time.Duration) time.Duration {
	if lifetime >= stable {
		s.delay = retryFirst
	}
	delay := s.delay
	s.delay = min(retryMax, s.delay*2)
	return delay
}

type attempt struct {
	epoch uint32
	ctx   context.Context
	abort context.CancelFunc
	inbox chan packet
	// Guarded by share.mu. Unacknowledged writes include the one in the
	// writer, any queued write and completed writes awaiting credit.
	unacknowledged opcode
	completed      opcode
	waiting        bool
	// A held poll has no response yet. Only completed answers in the
	// socket queue or the writer consume this separate allowance.
	pollReplies int
	pollBytes   int
	batchTimer  *time.Timer
}

type share struct {
	slot    uint32
	roots   *x509.CertPool
	out     *output
	writes  *budget
	stop    context.CancelFunc
	done    chan struct{}
	mu      sync.Mutex
	current *attempt
}

func startShare(parent context.Context, slot uint32, out *output, writes *budget, roots *x509.CertPool) *share {
	ctx, stop := context.WithCancel(parent)
	s := &share{slot: slot, roots: roots, out: out, writes: writes, stop: stop, done: make(chan struct{})}
	go s.run(ctx)
	return s
}

// Only this queue may feed its socket. A full queue disconnects that share
// instead of blocking commands and removals for other shares.
func (s *share) route(p packet) {
	batch := pollBatch(p.payload)
	if p.op == deliverPolls && !batch.valid() {
		p.op = disconnect
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	a := s.current
	if a == nil || a.epoch != p.epoch || a.ctx.Err() != nil {
		return
	}
	if p.op == awaitWrite {
		a.waiting = true
		s.flushIfWaiting(a)
		return
	}
	if p.op == armBatch {
		s.armBatch(a, time.Duration(p.payload[0])*time.Millisecond)
		return
	}
	if p.op == deliverPolls {
		if a.pollReplies+batch.count() > maxPollReplies || a.pollBytes+int(p.size()) > maxPollBytes {
			a.abort()
			return
		}
	} else if p.op == disconnect || a.unacknowledged >= maxPendingWrites {
		a.abort()
		return
	}
	if s.writes.reserve(p) {
		select {
		case a.inbox <- p:
			if p.op == deliver {
				a.unacknowledged++
			} else if p.op == deliverPolls {
				a.pollReplies += batch.count()
				a.pollBytes += int(p.size())
			}
			return
		default:
			s.writes.release(p)
		}
	}
	a.abort()
}

func (s *share) finish(a *attempt) {
	a.abort()
	s.mu.Lock()
	s.current = nil
	if a.batchTimer != nil {
		a.batchTimer.Stop()
	}
	s.mu.Unlock()
	close(a.inbox)
	for p := range a.inbox {
		s.writes.release(p)
	}
}

func (s *share) emit(a *attempt, op opcode, payload []byte) {
	s.out.send(packet{op: op, slot: s.slot, epoch: a.epoch, payload: payload})
}

// The high two opcode bits report one or two completed writes. Normal
// request/response traffic carries credit on its next frame. A Host with
// queued work asks for a standalone acknowledgement instead of waiting.
func (a *attempt) withCredit(op opcode) opcode {
	op |= a.completed << 6
	a.unacknowledged -= a.completed
	a.completed = 0
	return op
}

func (s *share) flushIfWaiting(a *attempt) {
	if a.waiting && a.completed != 0 {
		s.emit(a, a.withCredit(written), nil)
		a.waiting = false
	}
}

func (s *share) forward(a *attempt, data []byte) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if a.ctx.Err() != nil {
		return
	}
	s.emit(a, a.withCredit(frame), data)
}

func (s *share) run(ctx context.Context) {
	defer close(s.done)
	retry := schedule{delay: retryFirst}
	for epoch := uint32(1); ctx.Err() == nil; epoch++ {
		if epoch == 0 {
			s.out.abort()
			return
		}
		socketCtx, abort := context.WithCancel(ctx)
		a := &attempt{epoch: epoch, ctx: socketCtx, abort: abort, inbox: make(chan packet, maxPendingWrites+maxPollReplies)}
		s.mu.Lock()
		s.current = a
		s.mu.Unlock()
		if retry.deadline.IsZero() {
			retry.deadline = time.Now().Add(admissionWindow)
		}
		conn, status, err := s.connect(a, retry.deadline)
		var lifetime time.Duration
		if err != nil {
			s.finish(a)
			if ctx.Err() != nil {
				return
			}
			if !time.Now().Before(retry.deadline) {
				s.emit(a, terminal, []byte("deadline"))
				return
			}
			var certErr *tls.CertificateVerificationError
			if errors.As(err, &certErr) {
				s.emit(a, terminal, []byte("certificate"))
				return
			}
			s.emit(a, failed, []byte(strconv.Itoa(status)))
			if reason := retry.refused(status); reason != "" {
				s.emit(a, terminal, []byte(reason))
				return
			}
		} else {
			retry.failures = 0
			retry.deadline = time.Time{}
			started := time.Now()
			s.emit(a, opened, nil)
			s.serve(ctx, a, conn)
			s.finish(a)
			if ctx.Err() != nil {
				return
			}
			lifetime = time.Since(started)
		}
		s.emit(a, closed, nil)
		delay := retry.next(lifetime)
		if !retry.deadline.IsZero() {
			delay = min(delay, time.Until(retry.deadline))
		}
		select {
		case <-ctx.Done():
			return
		case <-time.After(delay):
		}
		if !retry.deadline.IsZero() && !time.Now().Before(retry.deadline) {
			s.emit(a, terminal, []byte("deadline"))
			return
		}
	}
}

// Each dial asks the adapter for a fresh URL. Frames from the previous
// socket precede this request on stdout, including its last access snapshot.
func (s *share) connect(a *attempt, until time.Time) (*relaySocket, int, error) {
	ctx, cancel := context.WithDeadline(a.ctx, until)
	defer cancel()
	s.emit(a, wantDial, nil)
	select {
	case <-ctx.Done():
		return nil, 0, ctx.Err()
	case p := <-a.inbox:
		defer s.writes.release(p)
		if p.op != dial {
			return nil, 0, errPacket
		}
		return dialRelay(ctx, p.payload, s.roots)
	}
}

type heartbeats struct{ unanswered int }

func (h *heartbeats) tick() (ping bool, expired bool) {
	h.unanswered++
	return h.unanswered == 1, h.unanswered >= 3
}

// Ping waits for the matching pong. A separate loop keeps the writer
// available while other data or an unsolicited pong can also prove liveness.
func (c *relaySocket) monitor(ctx context.Context) {
	tick := time.NewTicker(heartbeat)
	defer tick.Stop()
	var beats heartbeats
	for ctx.Err() == nil {
		select {
		case <-ctx.Done():
			return
		case <-tick.C:
			if c.activity.Swap(false) {
				beats.unanswered = 0
			}
			ping, expired := beats.tick()
			if expired {
				return
			}
			if ping {
				probe, cancel := context.WithTimeout(ctx, heartbeat)
				err := c.Ping(probe)
				timedOut := probe.Err() != nil
				cancel()
				if err != nil && !timedOut {
					return
				}
			}
		}
	}
}

func (s *share) serve(owner context.Context, a *attempt, conn *relaySocket) {
	var loops sync.WaitGroup
	loops.Go(func() {
		defer a.abort()
		conn.monitor(a.ctx)
	})
	loops.Go(func() {
		defer a.abort()
		conn.receive(func(data []byte) { s.forward(a, data) })
	})
	defer func() {
		a.abort()
		conn.close(owner.Err() != nil)
		loops.Wait()
	}()
	for a.ctx.Err() == nil {
		select {
		case <-a.ctx.Done():
			return
		case p := <-a.inbox:
			if p.op == deliverPolls {
				batch := pollBatch(p.payload)
				err := conn.sendPolls(a.ctx, batch)
				s.writes.release(p)
				if err != nil {
					return
				}
				s.mu.Lock()
				a.pollReplies -= batch.count()
				a.pollBytes -= int(p.size())
				s.mu.Unlock()
				continue
			}
			ok := p.op == deliver && conn.send(a.ctx, p.payload) == nil
			s.writes.release(p)
			if !ok {
				return
			}
			s.mu.Lock()
			a.completed++
			s.flushIfWaiting(a)
			s.mu.Unlock()
		}
	}
}
