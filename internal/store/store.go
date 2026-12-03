package store

import (
	"crypto/rand"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	"auto-giam-sm/internal/model"
)

type Store struct {
	mu           sync.RWMutex
	dataDir      string
	accountsPath string
	configPath   string
	vault        *SecretVault
	accounts     []model.Account
	servers      []model.ServerEntry
	settings     model.AppSettings

	logMu   sync.RWMutex
	logs    []model.LogEntry
	secrets map[string]struct{}
}

func New(dataDir string) (*Store, error) {
	if err := os.MkdirAll(dataDir, 0o755); err != nil {
		return nil, err
	}
	// Tự động nhận lại vault từ publish\data nếu người dùng đã lưu acc ở bản WinForms trước đó!
	adoptPublishVaultIfNeeded(dataDir)

	s := &Store{
		dataDir:      dataDir,
		accountsPath: filepath.Join(dataDir, "accounts.vault"),
		configPath:   filepath.Join(dataDir, "config.json"),
		vault:        NewSecretVault(dataDir),
		settings:     model.DefaultSettings(),
		secrets:      make(map[string]struct{}),
	}
	s.loadServersLocked()
	s.loadSettingsLocked()
	s.RegisterSecret(s.settings.CaptchaAPIKey)
	s.RegisterSecret(s.settings.TelegramToken)
	if err := s.loadAccountsLocked(); err != nil {
		s.AppendLog("QLTK", "WARN", "Không đọc được vault cũ: "+err.Error())
	}
	return s, nil
}

func adoptPublishVaultIfNeeded(dataDir string) {
	dstVault := filepath.Join(dataDir, "accounts.vault")
	if _, err := os.Stat(dstVault); err == nil {
		return
	}
	baseDir := filepath.Dir(dataDir)
	pubData := filepath.Join(baseDir, "publish", "data")
	srcVault := filepath.Join(pubData, "accounts.vault")
	srcKey := filepath.Join(pubData, "vault.key")
	if _, err := os.Stat(srcVault); err != nil {
		return
	}
	if _, err := os.Stat(srcKey); err != nil {
		return
	}
	if b, err := os.ReadFile(srcKey); err == nil {
		_ = writeFileAtomic(filepath.Join(dataDir, "vault.key"), b)
	}
	if b, err := os.ReadFile(srcVault); err == nil {
		_ = writeFileAtomic(dstVault, b)
	}
	if b, err := os.ReadFile(filepath.Join(pubData, "config.json")); err == nil {
		if _, err2 := os.Stat(filepath.Join(dataDir, "config.json")); err2 != nil {
			_ = writeFileAtomic(filepath.Join(dataDir, "config.json"), b)
		}
	}
}

func (s *Store) DataDir() string { return s.dataDir }

func (s *Store) loadSettingsLocked() {
	b, err := os.ReadFile(s.configPath)
	if err != nil {
		s.settings = model.DefaultSettings()
		s.settings.Normalize()
		return
	}
	cfg := model.DefaultSettings()
	if err := json.Unmarshal(b, &cfg); err == nil {
		cfg.Normalize()
		s.settings = cfg
	}
}

func (s *Store) loadAccountsLocked() error {
	blob, err := os.ReadFile(s.accountsPath)
	if err != nil {
		if os.IsNotExist(err) {
			s.accounts = []model.Account{}
			return nil
		}
		return err
	}
	plain, err := s.vault.Decrypt(blob)
	if err != nil {
		return err
	}
	var list []model.Account
	if err := json.Unmarshal(plain, &list); err != nil {
		return err
	}
	for i := range list {
		if strings.TrimSpace(list[i].ID) == "" {
			list[i].ID = NewID()
		}
		list[i].ServerID = model.FindServer(list[i].ServerID).ID
		list[i].Role = model.NormalizeRole(list[i].Role)
		if list[i].CustomMapID >= 0 && !model.IsKnownMap(list[i].CustomMapID) {
			list[i].CustomMapID = -1
		}
		if list[i].TargetPower < 0 {
			list[i].TargetPower = 0
		}
		s.RegisterSecret(list[i].Password)
	}
	s.accounts = list
	return nil
}

func (s *Store) saveAccountsLocked() error {
	b, err := json.MarshalIndent(s.accounts, "", "  ")
	if err != nil {
		return err
	}
	enc, err := s.vault.Encrypt(b)
	if err != nil {
		return err
	}
	return writeFileAtomic(s.accountsPath, enc)
}

func (s *Store) GetSettings() model.AppSettings {
	s.mu.RLock()
	defer s.mu.RUnlock()
	return s.settings
}

func (s *Store) SaveSettings(cfg model.AppSettings) error {
	cfg.Normalize()
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.settings.TargetMap > 0 && cfg.TargetMap != s.settings.TargetMap {
		// Đổi sang map mới -> reset tọa độ của map cũ để không tele vào tường map mới!
		if cfg.KepX == s.settings.KepX && cfg.KepY == s.settings.KepY {
			cfg.KepX, cfg.KepY = 0, 0
		}
		if cfg.VictimX == s.settings.VictimX && cfg.VictimY == s.settings.VictimY {
			cfg.VictimX, cfg.VictimY = 0, 0
		}
	}
	s.settings = cfg
	s.RegisterSecret(cfg.CaptchaAPIKey)
	s.RegisterSecret(cfg.TelegramToken)
	b, err := json.MarshalIndent(cfg, "", "  ")
	if err != nil {
		return err
	}
	return writeFileAtomic(s.configPath, b)
}

func (s *Store) ListAccounts() []model.Account {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.Account, len(s.accounts))
	copy(out, s.accounts)
	return out
}

func (s *Store) ListAccountViews() []model.AccountView {
	accs := s.ListAccounts()
	out := make([]model.AccountView, len(accs))
	for i, a := range accs {
		out[i] = a.ToView()
	}
	return out
}

func (s *Store) FindAccount(id string) (model.Account, bool) {
	s.mu.RLock()
	defer s.mu.RUnlock()
	for _, a := range s.accounts {
		if a.ID == id {
			return a, true
		}
	}
	return model.Account{}, false
}

func (s *Store) FindPassword(id string) string {
	acc, ok := s.FindAccount(id)
	if !ok {
		return ""
	}
	return acc.Password
}

func (s *Store) AddAccount(acc model.Account) (model.Account, error) {
	acc.Username = strings.TrimSpace(acc.Username)
	if acc.Username == "" || acc.Password == "" {
		return model.Account{}, fmt.Errorf("thiếu Username hoặc Password")
	}
	acc.ServerID = model.FindServer(acc.ServerID).ID
	acc.Role = model.NormalizeRole(acc.Role)
	if acc.CustomMapID >= 0 && !model.IsKnownMap(acc.CustomMapID) {
		acc.CustomMapID = -1
	}
	if acc.TargetPower < 0 {
		acc.TargetPower = 0
	}
	if strings.TrimSpace(acc.ID) == "" {
		acc.ID = NewID()
	}

	s.mu.Lock()
	defer s.mu.Unlock()
	for _, cur := range s.accounts {
		if strings.EqualFold(cur.Username, acc.Username) && cur.ServerID == acc.ServerID {
			return model.Account{}, fmt.Errorf("tài khoản %s trên máy chủ này đã tồn tại", acc.Username)
		}
	}
	s.RegisterSecret(acc.Password)
	s.accounts = append(s.accounts, acc)
	if err := s.saveAccountsLocked(); err != nil {
		return model.Account{}, err
	}
	return acc, nil
}

func (s *Store) UpdateAccount(updated model.Account) (model.Account, string, error) {
	updated.Username = strings.TrimSpace(updated.Username)
	if updated.Username == "" {
		return model.Account{}, "", fmt.Errorf("Username không được rỗng")
	}
	updated.ServerID = model.FindServer(updated.ServerID).ID
	updated.Role = model.NormalizeRole(updated.Role)
	if updated.CustomMapID >= 0 && !model.IsKnownMap(updated.CustomMapID) {
		updated.CustomMapID = -1
	}
	if updated.TargetPower < 0 {
		updated.TargetPower = 0
	}

	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.accounts {
		if s.accounts[i].ID == updated.ID {
			oldServer := s.accounts[i].ServerID
			if updated.Password == "" {
				updated.Password = s.accounts[i].Password
			}
			s.RegisterSecret(updated.Password)
			s.accounts[i] = updated
			if err := s.saveAccountsLocked(); err != nil {
				return model.Account{}, oldServer, err
			}
			return updated, oldServer, nil
		}
	}
	return model.Account{}, "", fmt.Errorf("không tìm thấy tài khoản cần sửa")
}

func (s *Store) DeleteAccounts(ids []string) int {
	kill := make(map[string]bool, len(ids))
	for _, id := range ids {
		kill[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	kept := make([]model.Account, 0, len(s.accounts))
	removed := 0
	for _, a := range s.accounts {
		if kill[a.ID] {
			removed++
			continue
		}
		kept = append(kept, a)
	}
	if removed > 0 {
		s.accounts = kept
		_ = s.saveAccountsLocked()
	}
	return removed
}

func (s *Store) AssignProxiesRoundRobin(lines []string, targetIDs ...string) (int, int) {
	valid := make([]string, 0, len(lines))
	invalid := 0
	for _, l := range lines {
		p := strings.TrimSpace(l)
		if p == "" || strings.HasPrefix(p, "#") {
			continue
		}
		if strings.Contains(p, ":") {
			valid = append(valid, p)
		} else {
			invalid++
		}
	}
	if len(valid) == 0 {
		return 0, invalid
	}
	want := make(map[string]bool, len(targetIDs))
	for _, id := range targetIDs {
		if id != "" {
			want[id] = true
		}
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	assigned := 0
	for i := range s.accounts {
		if len(want) > 0 && !want[s.accounts[i].ID] {
			continue
		}
		s.accounts[i].Proxy = valid[assigned%len(valid)]
		s.accounts[i].UseProxy = true
		assigned++
	}
	if assigned > 0 {
		_ = s.saveAccountsLocked()
	}
	return assigned, invalid
}

func (s *Store) BulkUpdate(ids []string, serverID, role string, clearProxy bool) int {
	want := make(map[string]bool, len(ids))
	for _, id := range ids {
		want[id] = true
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	changed := 0
	for i := range s.accounts {
		if len(want) > 0 && !want[s.accounts[i].ID] {
			continue
		}
		if strings.TrimSpace(serverID) != "" {
			s.accounts[i].ServerID = model.FindServer(serverID).ID
		}
		if strings.TrimSpace(role) != "" {
			s.accounts[i].Role = model.NormalizeRole(role)
		}
		if clearProxy {
			s.accounts[i].Proxy = ""
			s.accounts[i].UseProxy = false
		}
		changed++
	}
	if changed > 0 {
		_ = s.saveAccountsLocked()
	}
	return changed
}

func (s *Store) ImportText(content string, defaultRole string) (int, int) {
	role := model.NormalizeRole(defaultRole)
	lines := strings.Split(strings.ReplaceAll(content, "\r\n", "\n"), "\n")
	added := 0
	skipped := 0
	for _, raw := range lines {
		line := strings.TrimSpace(strings.TrimPrefix(raw, "\uFEFF"))
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		parts := splitImportLine(line)
		if len(parts) < 2 {
			skipped++
			continue
		}
		sv := model.FindServer("")
		if len(parts) >= 3 && strings.TrimSpace(parts[2]) != "" {
			sv = model.FindServer(parts[2])
		}
		proxy := ""
		if len(parts) >= 4 {
			proxy = strings.TrimSpace(parts[3])
		}
		_, err := s.AddAccount(model.Account{
			Username:    strings.TrimSpace(parts[0]),
			Password:    strings.TrimSpace(parts[1]),
			ServerID:    sv.ID,
			Role:        role,
			CustomMapID: -1,
			UseProxy:    proxy != "",
			Proxy:       proxy,
		})
		if err != nil {
			skipped++
		} else {
			added++
		}
	}
	return added, skipped
}

func splitImportLine(line string) []string {
	for _, sep := range []string{"|", "\t", ";"} {
		if strings.Contains(line, sep) {
			return strings.SplitN(line, sep, 4)
		}
	}
	if strings.Contains(line, ":") {
		segs := strings.Split(line, ":")
		if len(segs) <= 3 {
			return segs
		}
		return []string{segs[0], segs[1], segs[2], strings.Join(segs[3:], ":")}
	}
	return strings.Fields(line)
}

func (s *Store) RegisterSecret(secret string) {
	if len(secret) < 3 {
		return
	}
	s.logMu.Lock()
	s.secrets[secret] = struct{}{}
	s.logMu.Unlock()
}

func (s *Store) AppendLog(source, level, message string) model.LogEntry {
	s.logMu.Lock()
	defer s.logMu.Unlock()
	clean := message
	for sec := range s.secrets {
		if sec != "" && strings.Contains(clean, sec) {
			clean = strings.ReplaceAll(clean, sec, "***")
		}
	}
	entry := model.LogEntry{
		Time:    time.Now().Format("15:04:05"),
		Source:  source,
		Level:   strings.ToUpper(level),
		Message: clean,
	}
	s.logs = append(s.logs, entry)
	if len(s.logs) > 250 {
		s.logs = s.logs[len(s.logs)-250:]
	}
	return entry
}

func (s *Store) TailLogs(n int) []model.LogEntry {
	s.logMu.RLock()
	defer s.logMu.RUnlock()
	if n <= 0 || n >= len(s.logs) {
		out := make([]model.LogEntry, len(s.logs))
		copy(out, s.logs)
		return out
	}
	out := make([]model.LogEntry, n)
	copy(out, s.logs[len(s.logs)-n:])
	return out
}

func (s *Store) ClearLogs() {
	s.logMu.Lock()
	s.logs = nil
	s.logMu.Unlock()
}

func NewID() string {
	b := make([]byte, 6)
	_, _ = rand.Read(b)
	return hex.EncodeToString(b)
}

func writeFileAtomic(dst string, data []byte) error {
	if err := os.MkdirAll(filepath.Dir(dst), 0o755); err != nil {
		return err
	}
	tmp := dst + ".tmp." + NewID()
	if err := os.WriteFile(tmp, data, 0o600); err != nil {
		return err
	}
	if err := os.Rename(tmp, dst); err != nil {
		_ = os.Remove(dst)
		if err2 := os.Rename(tmp, dst); err2 != nil {
			_ = os.Remove(tmp)
			return err2
		}
	}
	return nil
}
