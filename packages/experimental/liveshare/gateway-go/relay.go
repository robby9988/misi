// Each registration uses either a verified TLS route or a loopback fixture.
// Redirects must never forward the registration headers to another peer.
package main

import (
	"context"
	"crypto/tls"
	"crypto/x509"
	"encoding/json"
	"net"
	"net/http"
	"net/http/httptrace"
	"net/url"
	"strconv"
	"strings"
	"sync/atomic"
	"time"
	"unicode/utf8"

	"github.com/coder/websocket"
)

type registration struct {
	URL    string `json:"url"`
	Bearer string `json:"bearer"`
	Owner  string `json:"owner"`
	Proxy  string `json:"proxy"`
}

type relaySocket struct {
	*websocket.Conn
	peer     net.Conn
	activity atomic.Bool
	// Reused by the single writer goroutine when expanding batched poll
	// replies into one Relay frame per request id.
	pollBuf []byte
}

func (r registration) endpoint(secure bool) (*url.URL, error) {
	u, err := url.Parse(r.URL)
	if err != nil || u.Hostname() == "" || u.User != nil ||
		u.Fragment != "" || !strings.HasSuffix(u.Path, "/__tunnel_gateway__") ||
		r.Bearer == "" || strings.ContainsAny(r.Bearer+r.Owner, "\r\n") {
		return nil, errPacket
	}
	if secure {
		if u.Scheme != "wss" {
			return nil, errPacket
		}
		return u, nil
	}
	port, err := strconv.ParseUint(u.Port(), 10, 16)
	if err != nil || port == 0 || u.Scheme != "ws" || r.Proxy != "" ||
		u.Host != net.JoinHostPort("127.0.0.1", u.Port()) {
		return nil, errPacket
	}
	return u, nil
}

func relayTransport(roots *x509.CertPool, proxy string) (*http.Transport, error) {
	transport := &http.Transport{
		DisableKeepAlives: true, MaxResponseHeaderBytes: 32 << 10,
		TLSHandshakeTimeout: 10 * time.Second, ResponseHeaderTimeout: 30 * time.Second,
	}
	if roots != nil {
		// net/http verifies both the HTTPS proxy and the tunnel endpoint
		// against their own hostnames. It sets Proxy-Authorization on CONNECT only.
		transport.TLSClientConfig = &tls.Config{RootCAs: roots, MinVersion: tls.VersionTLS12}
	}
	if proxy != "" {
		p, err := url.Parse(proxy)
		if err != nil || roots == nil || p.Hostname() == "" || p.Fragment != "" || p.RawQuery != "" ||
			(p.Path != "" && p.Path != "/") || (p.Scheme != "https" && (p.Scheme != "http" || p.User != nil)) {
			return nil, errPacket
		}
		transport.Proxy = http.ProxyURL(p)
	}
	return transport, nil
}

func dialRelay(ctx context.Context, data []byte, roots *x509.CertPool) (*relaySocket, int, error) {
	var r registration
	if !utf8.Valid(data) || json.Unmarshal(data, &r) != nil {
		return nil, 0, errPacket
	}
	u, err := r.endpoint(roots != nil)
	if err != nil {
		return nil, 0, err
	}
	transport, err := relayTransport(roots, r.Proxy)
	if err != nil {
		return nil, 0, err
	}
	headers := http.Header{}
	headers.Set("Authorization", "Bearer "+r.Bearer)
	if r.Owner != "" {
		headers.Set("X-Liveshare-Owner-Credential", r.Owner)
	}
	client := &http.Client{
		Transport:     transport,
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
	}
	socket := &relaySocket{}
	ctx, cancel := context.WithTimeout(ctx, 30*time.Second)
	defer cancel()
	ctx = httptrace.WithClientTrace(ctx, &httptrace.ClientTrace{
		GotConn: func(info httptrace.GotConnInfo) { socket.peer = info.Conn },
	})
	return socket.dial(ctx, u.String(), client, headers)
}

func (c *relaySocket) dial(ctx context.Context, address string, client *http.Client, headers http.Header) (*relaySocket, int, error) {
	conn, res, err := websocket.Dial(ctx, address, &websocket.DialOptions{
		HTTPClient: client, HTTPHeader: headers,
		OnPongReceived: func(context.Context, []byte) { c.activity.Store(true) },
	})
	if err != nil {
		if res != nil {
			return nil, res.StatusCode, err
		}
		return nil, 0, err
	}
	conn.SetReadLimit(maxMessage)
	c.Conn = conn
	return c, 0, nil
}

func (c *relaySocket) send(ctx context.Context, data []byte) error {
	ctx, cancel := context.WithTimeout(ctx, writeWait)
	defer cancel()
	return c.Write(ctx, websocket.MessageText, data)
}

func (c *relaySocket) receive(emit func([]byte)) {
	// The writer closes the connection on cancellation. Keep reading until
	// then so a normal close frame and its acknowledgement can complete.
	for {
		_, data, err := c.Read(context.Background())
		if err != nil || !utf8.Valid(data) {
			return
		}
		c.activity.Store(true)
		emit(data)
	}
}

func (c *relaySocket) close(graceful bool) {
	if graceful {
		// Bound the close handshake within the Host's one-second stop budget.
		c.peer.SetDeadline(time.Now().Add(200 * time.Millisecond))
		c.Close(websocket.StatusNormalClosure, "share removed")
	} else {
		c.CloseNow()
	}
}
