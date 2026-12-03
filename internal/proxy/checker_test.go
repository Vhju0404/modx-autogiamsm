package proxy

import "testing"

func TestParseAndNormalizeProxy(t *testing.T) {
	it, exp, err := ParseLineDetailed("1.2.3.4:8080:user1:pass1", "http")
	if err != nil || exp || it.Host != "1.2.3.4" || it.Port != 8080 || it.Username != "user1" || it.Password != "pass1" {
		t.Fatalf("unexpected parse: %+v exp=%v err=%v", it, exp, err)
	}
	if got := NormalizeRaw(it); got != "http://user1:pass1@1.2.3.4:8080" {
		t.Fatalf("NormalizeRaw = %q", got)
	}
	it2, exp2, err2 := ParseLineDetailed("socks5://u2:p2@5.6.7.8:1080", "http")
	if err2 != nil || !exp2 || it2.Type != "socks5" || it2.Port != 1080 {
		t.Fatalf("unexpected socks5 parse: %+v exp=%v err=%v", it2, exp2, err2)
	}
}
