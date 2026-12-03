package manager

import (
	"net"
	"testing"
	"time"
)

func TestProbeNROHandshakeOnConn(t *testing.T) {
	// Case 1: valid cmd -27 (0xE5) response with 4-byte session key
	c1, s1 := net.Pipe()
	go func() {
		defer s1.Close()
		buf := make([]byte, 3)
		_, _ = s1.Read(buf)
		if buf[0] == 0xE5 {
			_, _ = s1.Write([]byte{0xE5, 0x00, 0x05, 0x04, 1, 2, 3, 4})
		}
	}()
	if !ProbeNROHandshakeOnConn(c1, 2*time.Second) {
		t.Fatalf("expected valid NRO handshake to pass")
	}
	_ = c1.Close()

	// Case 2: invalid response header must fail
	c2, s2 := net.Pipe()
	go func() {
		defer s2.Close()
		buf := make([]byte, 3)
		_, _ = s2.Read(buf)
		_, _ = s2.Write([]byte{0x01, 0x00, 0x02, 0x00, 0x00})
	}()
	if ProbeNROHandshakeOnConn(c2, 2*time.Second) {
		t.Fatalf("expected non-NRO packet to fail")
	}
	_ = c2.Close()
}
