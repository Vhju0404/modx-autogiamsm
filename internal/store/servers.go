package store

import (
	"encoding/json"
	"errors"
	"os"
	"path/filepath"
	"strings"

	"auto-giam-sm/internal/model"
)

func (s *Store) serversPath() string {
	return filepath.Join(s.dataDir, "servers.json")
}

func (s *Store) loadServersLocked() {
	defs := append([]model.ServerEntry(nil), model.OfficialServers...)
	b, err := os.ReadFile(s.serversPath())
	if err != nil {
		s.servers = defs
		model.SetServers(s.servers)
		return
	}
	var list []model.ServerEntry
	if err := json.Unmarshal(b, &list); err != nil || len(list) == 0 {
		s.servers = defs
		model.SetServers(s.servers)
		return
	}
	// Bổ sung tự động các cụm server chính thức còn thiếu mà không ghi đè bản người dùng đã sửa.
	seen := make(map[string]bool, len(list))
	for i := range list {
		list[i].ID = strings.TrimSpace(list[i].ID)
		list[i].Name = strings.TrimSpace(list[i].Name)
		list[i].Host = strings.TrimSpace(list[i].Host)
		if list[i].Port <= 0 {
			list[i].Port = 14445
		}
		seen[strings.ToLower(list[i].ID)] = true
	}
	dirty := false
	for _, d := range defs {
		if !seen[strings.ToLower(d.ID)] {
			list = append(list, d)
			dirty = true
		}
	}
	for i := range list {
		list[i].Index = i
	}
	s.servers = list
	model.SetServers(s.servers)
	if dirty {
		_ = s.saveServersLocked()
	}
}

func (s *Store) saveServersLocked() error {
	for i := range s.servers {
		s.servers[i].Index = i
	}
	model.SetServers(s.servers)
	b, err := json.MarshalIndent(s.servers, "", "  ")
	if err != nil {
		return err
	}
	return writeFileAtomic(s.serversPath(), b)
}

func (s *Store) ListServers() []model.ServerEntry {
	s.mu.RLock()
	defer s.mu.RUnlock()
	out := make([]model.ServerEntry, len(s.servers))
	copy(out, s.servers)
	return out
}

func (s *Store) UpsertServer(sv model.ServerEntry) (model.ServerEntry, error) {
	sv.ID = strings.TrimSpace(sv.ID)
	sv.Name = strings.TrimSpace(sv.Name)
	sv.Host = strings.TrimSpace(sv.Host)
	if sv.Name == "" || sv.Host == "" || sv.Port <= 0 || sv.Port > 65535 {
		return model.ServerEntry{}, errors.New("cần nhập đủ Tên, Host/IP và Port (1..65535)")
	}
	if sv.ID == "" {
		sv.ID = "custom_" + NewID()
	}

	s.mu.Lock()
	defer s.mu.Unlock()
	for i := range s.servers {
		if strings.EqualFold(s.servers[i].ID, sv.ID) {
			sv.Index = i
			s.servers[i] = sv
			if err := s.saveServersLocked(); err != nil {
				return model.ServerEntry{}, err
			}
			return sv, nil
		}
	}
	sv.Index = len(s.servers)
	s.servers = append(s.servers, sv)
	if err := s.saveServersLocked(); err != nil {
		return model.ServerEntry{}, err
	}
	return sv, nil
}

func (s *Store) DeleteServer(id string) error {
	id = strings.TrimSpace(id)
	if id == "" {
		return errors.New("thiếu ID server")
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	if len(s.servers) <= 1 {
		return errors.New("không thể xóa server cuối cùng")
	}
	kept := make([]model.ServerEntry, 0, len(s.servers))
	removed := false
	for _, sv := range s.servers {
		if strings.EqualFold(sv.ID, id) {
			removed = true
			continue
		}
		kept = append(kept, sv)
	}
	if !removed {
		return errors.New("không tìm thấy server cần xóa")
	}
	s.servers = kept
	return s.saveServersLocked()
}

func (s *Store) ResetOfficialServers() error {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.servers = append([]model.ServerEntry(nil), model.OfficialServers...)
	return s.saveServersLocked()
}
