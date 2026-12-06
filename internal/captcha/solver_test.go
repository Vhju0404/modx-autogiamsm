package captcha

import (
	"context"
	"net/http"
	"net/http/httptest"
	"testing"
)

func TestParseAnswerFormats(t *testing.T) {
	cases := []struct {
		raw  string
		want string
	}{
		{"true|12345", "12345"},
		{"OK|ab12cd", "ab12cd"},
		{`{"ok":true,"captcha":"98765"}`, "98765"},
		{`{"success":true,"text":"4567"}`, "4567"},
		{"54321", "54321"},
	}
	for _, tc := range cases {
		got, errMsg := ParseAnswer(tc.raw)
		if got != tc.want || errMsg != "" {
			t.Fatalf("ParseAnswer(%q) = (%q, %q), want %q", tc.raw, got, errMsg, tc.want)
		}
	}
	if ans, errMsg := ParseAnswer(`{"ok":false,"error":"invalid key"}`); ans != "" || errMsg == "" {
		t.Fatalf("expected error on false json, got (%q, %q)", ans, errMsg)
	}
}

func TestSolveAndCheckKey(t *testing.T) {
	srv := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/api/solve-text":
			_, _ = w.Write([]byte("true|84219"))
		case "/api/key-info":
			_, _ = w.Write([]byte(`{"ok":true,"enabled":true,"expired":false,"daily_limit":500,"today_used":12,"label":"ModX"}`))
		default:
			w.WriteHeader(http.StatusNotFound)
		}
	}))
	defer srv.Close()

	ans, _, err := SolveBase64(context.Background(), srv.URL+"/api/solve-text", "k_test", "iVBORw0KGgo=")
	if err != nil || ans != "84219" {
		t.Fatalf("SolveBase64 failed: ans=%q err=%v", ans, err)
	}
	chk := CheckKey(context.Background(), srv.URL+"/api/solve-text", "k_test")
	if !chk.Alive || chk.Status != "alive" || chk.Protocol != "key-info" {
		t.Fatalf("CheckKey unexpected: %+v", chk)
	}
}
