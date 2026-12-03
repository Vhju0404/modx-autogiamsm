//go:build windows

package store

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/rand"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"syscall"
	"unsafe"
)

var (
	crypt32                = syscall.NewLazyDLL("crypt32.dll")
	procCryptProtectData   = crypt32.NewProc("CryptProtectData")
	procCryptUnprotectData = crypt32.NewProc("CryptUnprotectData")
	kernel32Vault          = syscall.NewLazyDLL("kernel32.dll")
	procLocalFree          = kernel32Vault.NewProc("LocalFree")

	vaultMagic   = []byte("AGSM")
	vaultEntropy = []byte("AutoGiamSM.VaultKey.v2")
)

const (
	vaultVersion    byte = 0x02
	vaultHeaderSize      = 5
	vaultKeySize         = 32
	vaultNonceSize       = 12
	vaultTagSize         = 16
)

type dataBlob struct {
	cbData uint32
	pbData *byte
}

func makeBlob(b []byte) *dataBlob {
	if len(b) == 0 {
		return &dataBlob{}
	}
	return &dataBlob{cbData: uint32(len(b)), pbData: &b[0]}
}

func dpapiProtect(plain, entropy []byte) ([]byte, error) {
	inBlob := makeBlob(plain)
	entBlob := makeBlob(entropy)
	var outBlob dataBlob
	r, _, err := procCryptProtectData.Call(
		uintptr(unsafe.Pointer(inBlob)),
		0,
		uintptr(unsafe.Pointer(entBlob)),
		0, 0, 0,
		uintptr(unsafe.Pointer(&outBlob)),
	)
	if r == 0 {
		return nil, fmt.Errorf("CryptProtectData: %w", err)
	}
	defer procLocalFree.Call(uintptr(unsafe.Pointer(outBlob.pbData)))
	out := make([]byte, outBlob.cbData)
	copy(out, unsafe.Slice(outBlob.pbData, outBlob.cbData))
	return out, nil
}

func dpapiUnprotect(cipherBytes, entropy []byte) ([]byte, error) {
	inBlob := makeBlob(cipherBytes)
	entBlob := makeBlob(entropy)
	var outBlob dataBlob
	r, _, err := procCryptUnprotectData.Call(
		uintptr(unsafe.Pointer(inBlob)),
		0,
		uintptr(unsafe.Pointer(entBlob)),
		0, 0, 0,
		uintptr(unsafe.Pointer(&outBlob)),
	)
	if r == 0 {
		return nil, fmt.Errorf("CryptUnprotectData: %w", err)
	}
	defer procLocalFree.Call(uintptr(unsafe.Pointer(outBlob.pbData)))
	out := make([]byte, outBlob.cbData)
	copy(out, unsafe.Slice(outBlob.pbData, outBlob.cbData))
	return out, nil
}

// SecretVault tương thích 100% định dạng AGSM v2 (DPAPI + AES-256-GCM) của AutoGiamSM.
type SecretVault struct {
	keyPath string
}

func NewSecretVault(dataDir string) *SecretVault {
	_ = os.MkdirAll(dataDir, 0o755)
	return &SecretVault{keyPath: filepath.Join(dataDir, "vault.key")}
}

func (v *SecretVault) loadOrCreateKey() ([]byte, error) {
	if data, err := os.ReadFile(v.keyPath); err == nil && len(data) > 0 {
		key, err := dpapiUnprotect(data, vaultEntropy)
		if err != nil {
			return nil, err
		}
		if len(key) != vaultKeySize {
			return nil, errors.New("độ dài vault.key không hợp lệ")
		}
		return key, nil
	}
	key := make([]byte, vaultKeySize)
	if _, err := rand.Read(key); err != nil {
		return nil, err
	}
	protected, err := dpapiProtect(key, vaultEntropy)
	if err != nil {
		return nil, err
	}
	if err := writeFileAtomic(v.keyPath, protected); err != nil {
		return nil, err
	}
	return key, nil
}

func (v *SecretVault) Encrypt(plaintext []byte) ([]byte, error) {
	key, err := v.loadOrCreateKey()
	if err != nil {
		return nil, err
	}
	defer zeroBytes(key)

	block, err := aes.NewCipher(key)
	if err != nil {
		return nil, err
	}
	gcm, err := cipher.NewGCM(block)
	if err != nil {
		return nil, err
	}

	header := make([]byte, vaultHeaderSize)
	copy(header, vaultMagic)
	header[4] = vaultVersion

	nonce := make([]byte, vaultNonceSize)
	if _, err := rand.Read(nonce); err != nil {
		return nil, err
	}

	// Go GCM Seal appends tag at the end: cipher || tag.
	// SecretVault.cs format is: header(5) || nonce(12) || tag(16) || cipher.
	sealed := gcm.Seal(nil, nonce, plaintext, header)
	if len(sealed) < vaultTagSize {
		return nil, errors.New("lỗi mã hóa GCM")
	}
	ctLen := len(sealed) - vaultTagSize
	ct := sealed[:ctLen]
	tag := sealed[ctLen:]

	out := make([]byte, vaultHeaderSize+vaultNonceSize+vaultTagSize+ctLen)
	copy(out[0:vaultHeaderSize], header)
	copy(out[vaultHeaderSize:vaultHeaderSize+vaultNonceSize], nonce)
	copy(out[vaultHeaderSize+vaultNonceSize:vaultHeaderSize+vaultNonceSize+vaultTagSize], tag)
	copy(out[vaultHeaderSize+vaultNonceSize+vaultTagSize:], ct)
	return out, nil
}

func (v *SecretVault) Decrypt(blob []byte) ([]byte, error) {
	minLen := vaultHeaderSize + vaultNonceSize + vaultTagSize
	if len(blob) < minLen {
		return nil, errors.New("dữ liệu vault bị hỏng")
	}
	if string(blob[:4]) != string(vaultMagic) || blob[4] != vaultVersion {
		return nil, errors.New("sai định dạng vault AGSM v2")
	}
	rawKey, err := os.ReadFile(v.keyPath)
	if err != nil {
		return nil, err
	}
	key, err := dpapiUnprotect(rawKey, vaultEntropy)
	if err != nil {
		return nil, err
	}
	defer zeroBytes(key)

	block, err := aes.NewCipher(key)
	if err != nil {
		return nil, err
	}
	gcm, err := cipher.NewGCM(block)
	if err != nil {
		return nil, err
	}

	aad := blob[0:vaultHeaderSize]
	nonce := blob[vaultHeaderSize : vaultHeaderSize+vaultNonceSize]
	tag := blob[vaultHeaderSize+vaultNonceSize : vaultHeaderSize+vaultNonceSize+vaultTagSize]
	ct := blob[vaultHeaderSize+vaultNonceSize+vaultTagSize:]

	combined := make([]byte, len(ct)+len(tag))
	copy(combined, ct)
	copy(combined[len(ct):], tag)
	return gcm.Open(nil, nonce, combined, aad)
}

func zeroBytes(b []byte) {
	for i := range b {
		b[i] = 0
	}
}
