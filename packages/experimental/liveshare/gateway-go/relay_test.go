package main

import (
	"bytes"
	"context"
	"crypto/tls"
	"crypto/x509"
	"encoding/json"
	"encoding/pem"
	"errors"
	"io"
	"log"
	"net"
	"net/http"
	"net/http/httptest"
	"net/url"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/coder/websocket"
)

func TestRegistrationPolicy(t *testing.T) {
	for _, tc := range []struct {
		address       string
		secure, valid bool
	}{
		{"ws://127.0.0.1:4321", false, true},
		{"ws://127.0.0.1:4321", true, false},
		{"wss://relay.invalid", true, true},
		{"ws://relay.invalid", false, false},
		{"wss://user@relay.invalid", true, false},
		{"wss://relay.invalid", false, false},
		{"https://relay.invalid", true, false},
	} {
		reg := registration{URL: tc.address + "/__tunnel_gateway__", Bearer: "fixture"}
		if _, err := reg.endpoint(tc.secure); (err == nil) != tc.valid {
			t.Fatal("unexpected endpoint decision")
		}
	}
	roots := x509.NewCertPool()
	for _, proxy := range []string{"http://user:test@127.0.0.1:4321", "socks5://127.0.0.1:1234", "http://127.0.0.1:4321/path", "http://:80", "http://127.0.0.1?x=1"} {
		if _, err := relayTransport(roots, proxy); err == nil {
			t.Fatal("accepted invalid proxy")
		}
	}
	if _, err := relayTransport(nil, "http://127.0.0.1:1234"); err == nil {
		t.Fatal("proxied the cleartext fixture")
	}
	if _, err := relayTransport(roots, "http://127.0.0.1:1234"); err != nil {
		t.Fatal("rejected CONNECT")
	}
	for _, invalid := range []registration{
		{URL: "wss://relay.invalid/__tunnel_gateway__", Bearer: "bad\r\nheader"},
		{URL: "wss://relay.invalid/__tunnel_gateway__", Owner: "bad\nowner", Bearer: "fixture"},
		{URL: "wss://relay.invalid/__tunnel_gateway__"},
	} {
		if _, err := invalid.endpoint(true); err == nil {
			t.Fatal("invalid credentials")
		}
	}
}

func TestTrustMustPrecedeShares(t *testing.T) {
	client := httptest.NewTLSServer(http.NotFoundHandler())
	defer client.Close()
	root := packet{op: trustRoots, payload: []byte("invalid")}
	if run(bytes.NewReader(root.encode()), io.Discard) {
		t.Fatal("accepted empty trust store")
	}
	root.payload = pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: client.Certificate().Raw})
	if !run(bytes.NewReader(root.encode()), io.Discard) {
		t.Fatal("rejected trust store")
	}
	if run(bytes.NewReader(append(root.encode(), root.encode()...)), io.Discard) {
		t.Fatal("replaced trust")
	}
	raw := append(packet{op: add, slot: 1}.encode(), root.encode()...)
	if run(bytes.NewReader(raw), io.Discard) {
		t.Fatal("changed trust after first share")
	}
}

func TestVerifiedTunnel(t *testing.T) {
	ctx, cancel := context.WithTimeout(t.Context(), 10*time.Second)
	defer cancel()
	var hits, forwarded atomic.Int32
	relay := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		hits.Add(1)
		if r.TLS == nil || r.Header.Get("Authorization") != "Bearer fixture" || r.Header.Get("X-Liveshare-Owner-Credential") != "owner" || r.Header.Get("Proxy-Authorization") != "" {
			t.Error("misdirected registration headers")
			http.Error(w, "refused", 403)
			return
		}
		if r.URL.Query().Has("redirect") {
			http.Redirect(w, r, "/forbidden", 307)
			return
		}
		if r.URL.Path != "/__tunnel_gateway__" {
			t.Error("followed redirect")
			http.NotFound(w, r)
			return
		}
		c, err := websocket.Accept(w, r, nil)
		if err != nil {
			t.Error("accept failed")
			return
		}
		defer c.CloseNow()
		_, msg, err := c.Read(ctx)
		if err != nil || string(msg) != "test" {
			t.Error("bad request")
			return
		}
		if c.Write(ctx, websocket.MessageText, msg) != nil {
			t.Error("echo failed")
		}
		c.Close(websocket.StatusNormalClosure, "")
	}))
	relay.Config.ErrorLog = log.New(io.Discard, "", 0)
	defer relay.Close()
	proxy := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodConnect || r.TLS == nil || r.Header.Get("Proxy-Authorization") == "" ||
			r.Header.Get("Authorization") != "" || r.Header.Get("X-Liveshare-Owner-Credential") != "" ||
			!strings.HasPrefix(r.Host, "example.com:") {
			t.Error("proxy received wrong target or credentials")
			http.Error(w, "refused", 403)
			return
		}
		dest, err := net.DialTimeout("tcp", relay.Listener.Addr().String(), time.Second)
		if err != nil {
			t.Error("fixture unavailable")
			return
		}
		defer dest.Close()
		tunnel, _, err := w.(http.Hijacker).Hijack()
		if err != nil {
			t.Error("hijack failed")
			return
		}
		defer tunnel.Close()
		forwarded.Add(1)
		tunnel.SetDeadline(time.Now().Add(5 * time.Second))
		dest.SetDeadline(time.Now().Add(5 * time.Second))
		io.WriteString(tunnel, "HTTP/1.1 200 Connection Established\r\n\r\n")
		copied := make(chan struct{})
		go func() { defer close(copied); io.Copy(dest, tunnel); dest.Close() }()
		io.Copy(tunnel, dest)
		tunnel.Close()
		<-copied
	}))
	defer proxy.Close()
	reg := registration{URL: "wss://" + relay.Listener.Addr().String() + "/__tunnel_gateway__", Bearer: "fixture", Owner: "owner"}
	roots := x509.NewCertPool()
	dial := func() (*relaySocket, int, error) {
		body, err := json.Marshal(reg)
		if err != nil {
			t.Fatal("encode")
		}
		return dialRelay(ctx, body, roots)
	}
	var invalid *tls.CertificateVerificationError
	if _, _, err := dial(); !errors.As(err, &invalid) || hits.Load() != 0 {
		t.Fatal("untrusted relay")
	}
	roots.AddCert(relay.Certificate())
	roots.AddCert(proxy.Certificate())
	reg.URL = strings.Replace(reg.URL, "127.0.0.1", "localhost", 1)
	if _, _, err := dial(); !errors.As(err, &invalid) || hits.Load() != 0 {
		t.Fatal("accepted a trusted certificate issued for a different host")
	}
	reg.URL = "wss://" + relay.Listener.Addr().String() + "/__tunnel_gateway__"
	reg.URL += "?redirect"
	if _, status, err := dial(); err == nil || status != 307 || hits.Load() != 1 {
		t.Fatal("redirect")
	}
	p, _ := url.Parse(proxy.URL)
	p.User = url.UserPassword("local", "fixture")
	reg.Proxy = p.String()
	reg.URL = "wss://example.com:443/__tunnel_gateway__"
	conn, _, err := dial()
	if err != nil {
		t.Fatal("verified proxy dial failed")
	}
	defer conn.close(false)
	if err := conn.send(ctx, []byte("test")); err != nil {
		t.Fatal("send failed")
	}
	_, reply, err := conn.Read(ctx)
	if err != nil || string(reply) != "test" || hits.Load() != 2 || forwarded.Load() != 1 {
		t.Fatal("tunnel did not deliver")
	}
}
