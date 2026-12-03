package proxy

import (
	"context"
	"encoding/base64"
	"errors"
	"fmt"
	"io"
	"net"
	"strconv"
	"strings"
	"sync"
	"time"
)

// Item biểu diễn 1 dòng proxy đã chuẩn hóa cùng trạng thái kiểm tra live/die.
type Item struct {
	Raw        string `json:"raw"`
	Normalized string `json:"normalized"`
	Type       string `json:"type"` // "http" | "socks5"
	Host       string `json:"host"`
	Port       int    `json:"port"`
	Username   string `json:"username,omitempty"`
	Password   string `json:"password,omitempty"`
	Alive      bool   `json:"alive"`
	Status     string `json:"status"` // "live" | "die" | "invalid"
	PingMs     int64  `json:"ping_ms"`
	Error      string `json:"error,omitempty"`
}

// ParseLineDetailed nhận mọi định dạng proxy phổ biến (ip:port, ip:port:u:p, u:p@ip:port, http://, socks5://).
func ParseLineDetailed(raw string, defaultType string) (Item, bool, error) {
	line := strings.TrimSpace(strings.Map(func(r rune) rune {
		if r == '\u200b' || r == '\ufeff' || r == '\r' || r == '"' || r == '\'' {
			return -1
		}
		return r
	}, raw))
	if line == "" || strings.HasPrefix(line, "#") {
		return Item{}, false, errors.New("dòng trống")
	}

	pType := strings.ToLower(strings.TrimSpace(defaultType))
	if pType != "socks5" {
		pType = "http"
	}
	explicitType := false

	work := strings.TrimRight(line, "/")
	lowWork := strings.ToLower(work)
	switch {
	case strings.HasPrefix(lowWork, "socks5h://"):
		pType, explicitType, work = "socks5", true, work[len("socks5h://"):]
	case strings.HasPrefix(lowWork, "socks5://"):
		pType, explicitType, work = "socks5", true, work[len("socks5://"):]
	case strings.HasPrefix(lowWork, "socks://"):
		pType, explicitType, work = "socks5", true, work[len("socks://"):]
	case strings.HasPrefix(lowWork, "https://"):
		pType, explicitType, work = "http", true, work[len("https://"):]
	case strings.HasPrefix(lowWork, "http://"):
		pType, explicitType, work = "http", true, work[len("http://"):]
	}

	var host, user, pass string
	var port int

	if strings.Contains(work, "@") {
		at := strings.LastIndex(work, "@")
		left := strings.TrimSpace(work[:at])
		right := strings.TrimSpace(work[at+1:])
		if h, p, ok := splitHostPort(right); ok {
			host, port = h, p
			user, pass = splitCred(left)
		} else if h, p, ok := splitHostPort(left); ok {
			host, port = h, p
			user, pass = splitCred(right)
		} else {
			return Item{}, explicitType, fmt.Errorf("sai định dạng host:port")
		}
	} else {
		fields := strings.FieldsFunc(work, func(r rune) bool {
			return r == ':' || r == '|' || r == ',' || r == ';' || r == ' ' || r == '\t'
		})
		if len(fields) >= 3 {
			f0 := strings.ToLower(fields[0])
			if f0 == "socks5" || f0 == "socks" {
				pType, explicitType, fields = "socks5", true, fields[1:]
			} else if f0 == "http" || f0 == "https" {
				pType, explicitType, fields = "http", true, fields[1:]
			}
		}
		if len(fields) < 2 {
			return Item{}, explicitType, errors.New("sai định dạng proxy")
		}
		if p, ok := parseValidPort(fields[1]); ok && looksLikeHost(fields[0]) {
			host, port = strings.TrimSpace(fields[0]), p
			if len(fields) >= 3 {
				user = strings.TrimSpace(fields[2])
			}
			if len(fields) >= 4 {
				pass = strings.TrimSpace(strings.Join(fields[3:], ":"))
			}
		} else if len(fields) >= 4 {
			if p, ok := parseValidPort(fields[len(fields)-1]); ok && looksLikeHost(fields[len(fields)-2]) {
				host, port = strings.TrimSpace(fields[len(fields)-2]), p
				user = strings.TrimSpace(fields[0])
				pass = strings.TrimSpace(strings.Join(fields[1:len(fields)-2], ":"))
			} else {
				return Item{}, explicitType, errors.New("port hoặc host không hợp lệ")
			}
		} else {
			return Item{}, explicitType, errors.New("port không hợp lệ")
		}
	}

	if host == "" || !looksLikeHost(host) {
		return Item{}, explicitType, errors.New("host/IP không hợp lệ")
	}

	it := Item{
		Raw:      line,
		Type:     pType,
		Host:     host,
		Port:     port,
		Username: user,
		Password: pass,
		Status:   "unknown",
	}
	it.Normalized = NormalizeRaw(it)
	return it, explicitType, nil
}

// NormalizeRaw đưa proxy về dạng chuẩn để ModProxy C# nhận chính xác giao thức HTTP/SOCKS5.
func NormalizeRaw(p Item) string {
	if p.Host == "" || p.Port <= 0 {
		return ""
	}
	scheme := "http"
	if strings.ToLower(p.Type) == "socks5" {
		scheme = "socks5"
	}
	if p.Username != "" {
		return fmt.Sprintf("%s://%s:%s@%s:%d", scheme, p.Username, p.Password, p.Host, p.Port)
	}
	return fmt.Sprintf("%s://%s:%d", scheme, p.Host, p.Port)
}

// DialTarget mở kết nối TCP xuyên qua Proxy (HTTP CONNECT hoặc SOCKS5) tới đích.
func DialTarget(ctx context.Context, p Item, targetHost string, targetPort int, timeout time.Duration) (net.Conn, error) {
	if timeout <= 0 {
		timeout = 5 * time.Second
	}
	dialer := net.Dialer{Timeout: timeout}
	addr := net.JoinHostPort(p.Host, strconv.Itoa(p.Port))
	conn, err := dialer.DialContext(ctx, "tcp", addr)
	if err != nil {
		return nil, err
	}
	_ = conn.SetDeadline(time.Now().Add(timeout))
	if strings.ToLower(p.Type) == "socks5" {
		if err := handshakeSOCKS5(conn, p, targetHost, targetPort); err != nil {
			_ = conn.Close()
			return nil, err
		}
	} else {
		if err := handshakeHTTPConnect(conn, p, targetHost, targetPort); err != nil {
			_ = conn.Close()
			return nil, err
		}
	}
	_ = conn.SetDeadline(time.Time{})
	return conn, nil
}

// CheckOneAuto tự nhận diện giao thức (thử HTTP rồi SOCKS5 nếu không ghi rõ) và đo ping thật tới server NRO.
func CheckOneAuto(ctx context.Context, raw, targetHost string, targetPort int, timeout time.Duration) Item {
	it, explicit, err := ParseLineDetailed(raw, "http")
	if err != nil {
		return Item{Raw: strings.TrimSpace(raw), Status: "invalid", Error: err.Error()}
	}
	if ok, ping, err1 := checkOnce(ctx, it, targetHost, targetPort, timeout); ok {
		it.Alive, it.Status, it.PingMs, it.Normalized = true, "live", ping, NormalizeRaw(it)
		return it
	} else if !explicit {
		alt := it
		if alt.Type == "http" {
			alt.Type = "socks5"
		} else {
			alt.Type = "http"
		}
		if ok2, ping2, _ := checkOnce(ctx, alt, targetHost, targetPort, timeout); ok2 {
			alt.Alive, alt.Status, alt.PingMs, alt.Normalized = true, "live", ping2, NormalizeRaw(alt)
			return alt
		}
		it.Status, it.Error = "die", err1.Error()
		return it
	} else {
		it.Status, it.Error = "die", err1.Error()
		return it
	}
}

// CheckLines kiểm tra song song danh sách dòng proxy với concurrency giới hạn.
func CheckLines(ctx context.Context, lines []string, targetHost string, targetPort int, concurrency int) []Item {
	clean := make([]string, 0, len(lines))
	for _, l := range lines {
		s := strings.TrimSpace(l)
		if s == "" || strings.HasPrefix(s, "#") {
			continue
		}
		clean = append(clean, s)
	}
	if len(clean) == 0 {
		return []Item{}
	}
	if targetHost == "" {
		targetHost = "dragon1.teamobi.com"
	}
	if targetPort <= 0 {
		targetPort = 14445
	}
	if concurrency <= 0 {
		concurrency = 16
	}
	if concurrency > len(clean) {
		concurrency = len(clean)
	}

	out := make([]Item, len(clean))
	jobs := make(chan int, len(clean))
	for i := range clean {
		jobs <- i
	}
	close(jobs)

	var wg sync.WaitGroup
	for w := 0; w < concurrency; w++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for idx := range jobs {
				out[idx] = CheckOneAuto(ctx, clean[idx], targetHost, targetPort, 5*time.Second)
			}
		}()
	}
	wg.Wait()
	return out
}

func checkOnce(ctx context.Context, p Item, targetHost string, targetPort int, timeout time.Duration) (bool, int64, error) {
	start := time.Now()
	conn, err := DialTarget(ctx, p, targetHost, targetPort, timeout)
	if err != nil {
		return false, 0, err
	}
	_ = conn.Close()
	return true, time.Since(start).Milliseconds(), nil
}

func handshakeHTTPConnect(conn net.Conn, p Item, targetHost string, targetPort int) error {
	var b strings.Builder
	fmt.Fprintf(&b, "CONNECT %s:%d HTTP/1.1\r\nHost: %s:%d\r\n", targetHost, targetPort, targetHost, targetPort)
	if p.Username != "" {
		auth := base64.StdEncoding.EncodeToString([]byte(p.Username + ":" + p.Password))
		fmt.Fprintf(&b, "Proxy-Authorization: Basic %s\r\n", auth)
	}
	b.WriteString("\r\n")
	if _, err := conn.Write([]byte(b.String())); err != nil {
		return err
	}
	var hdr []byte
	var one [1]byte
	for len(hdr) < 8192 {
		if _, err := conn.Read(one[:]); err != nil {
			return err
		}
		hdr = append(hdr, one[0])
		n := len(hdr)
		if n >= 4 && hdr[n-4] == '\r' && hdr[n-3] == '\n' && hdr[n-2] == '\r' && hdr[n-1] == '\n' {
			firstLine := string(hdr)
			if idx := strings.Index(firstLine, "\r\n"); idx >= 0 {
				firstLine = firstLine[:idx]
			}
			if !strings.Contains(firstLine, " 200") {
				return fmt.Errorf("HTTP từ chối: %s", strings.TrimSpace(firstLine))
			}
			return nil
		}
	}
	return errors.New("HTTP header không hợp lệ")
}

func handshakeSOCKS5(conn net.Conn, p Item, targetHost string, targetPort int) error {
	hasAuth := p.Username != ""
	greet := []byte{0x05, 0x01, 0x00}
	if hasAuth {
		greet = []byte{0x05, 0x02, 0x00, 0x02}
	}
	if _, err := conn.Write(greet); err != nil {
		return err
	}
	resp := make([]byte, 2)
	if _, err := io.ReadFull(conn, resp); err != nil {
		return err
	}
	if resp[0] != 0x05 {
		return errors.New("không phải SOCKS5")
	}
	if resp[1] == 0x02 {
		if !hasAuth || len(p.Username) > 255 || len(p.Password) > 255 {
			return errors.New("SOCKS5 yêu cầu user/pass hợp lệ")
		}
		authReq := make([]byte, 0, 3+len(p.Username)+len(p.Password))
		authReq = append(authReq, 0x01, byte(len(p.Username)))
		authReq = append(authReq, []byte(p.Username)...)
		authReq = append(authReq, byte(len(p.Password)))
		authReq = append(authReq, []byte(p.Password)...)
		if _, err := conn.Write(authReq); err != nil {
			return err
		}
		authResp := make([]byte, 2)
		if _, err := io.ReadFull(conn, authResp); err != nil {
			return err
		}
		if authResp[1] != 0x00 {
			return errors.New("sai mật khẩu SOCKS5")
		}
	} else if resp[1] != 0x00 {
		return fmt.Errorf("SOCKS5 method 0x%02x bị từ chối", resp[1])
	}
	if len(targetHost) > 255 {
		return errors.New("domain quá dài")
	}
	req := make([]byte, 0, 7+len(targetHost))
	req = append(req, 0x05, 0x01, 0x00, 0x03, byte(len(targetHost)))
	req = append(req, []byte(targetHost)...)
	req = append(req, byte(targetPort>>8), byte(targetPort&0xFF))
	if _, err := conn.Write(req); err != nil {
		return err
	}
	hdr := make([]byte, 4)
	if _, err := io.ReadFull(conn, hdr); err != nil {
		return err
	}
	if hdr[0] != 0x05 || hdr[1] != 0x00 {
		return fmt.Errorf("SOCKS5 CONNECT lỗi %d", hdr[1])
	}
	restLen := 0
	switch hdr[3] {
	case 0x01:
		restLen = 6
	case 0x03:
		lbuf := make([]byte, 1)
		if _, err := io.ReadFull(conn, lbuf); err != nil {
			return err
		}
		restLen = int(lbuf[0]) + 2
	case 0x04:
		restLen = 18
	default:
		return errors.New("SOCKS5 atyp không hợp lệ")
	}
	discard := make([]byte, restLen)
	_, err := io.ReadFull(conn, discard)
	return err
}

func parseValidPort(s string) (int, bool) {
	p, err := strconv.Atoi(strings.TrimSpace(s))
	return p, err == nil && p > 0 && p <= 65535
}

func splitHostPort(s string) (string, int, bool) {
	parts := strings.FieldsFunc(s, func(r rune) bool {
		return r == ':' || r == '|' || r == ',' || r == ';' || r == ' '
	})
	if len(parts) != 2 {
		return "", 0, false
	}
	p, ok := parseValidPort(parts[1])
	if !ok || !looksLikeHost(parts[0]) {
		return "", 0, false
	}
	return strings.TrimSpace(parts[0]), p, true
}

func splitCred(s string) (string, string) {
	if idx := strings.IndexAny(s, ":|,;"); idx >= 0 {
		return strings.TrimSpace(s[:idx]), strings.TrimSpace(s[idx+1:])
	}
	return strings.TrimSpace(s), ""
}

func looksLikeHost(h string) bool {
	h = strings.TrimSpace(h)
	if h == "" || strings.ContainsAny(h, " \t/\\") {
		return false
	}
	if ip := net.ParseIP(h); ip != nil {
		return true
	}
	return strings.Contains(h, ".") || strings.EqualFold(h, "localhost")
}
