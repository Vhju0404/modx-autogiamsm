package main

import (
	"context"
	"embed"
	"flag"
	"fmt"
	"io/fs"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"time"

	"auto-giam-sm/internal/launcher"
)

//go:embed all:frontend
var frontendAssets embed.FS

//go:embed build/windows/icon.ico
var appIconBytes []byte

func resolveBaseDir() string {
	wd, _ := os.Getwd()
	if exe, err := os.Executable(); err == nil {
		exeDir := filepath.Dir(exe)
		if hasItem(exeDir, "game") || hasItem(exeDir, "go.mod") {
			return exeDir
		}
		if wd != "" && (hasItem(wd, "game") || hasItem(wd, "go.mod")) {
			return wd
		}
		return exeDir
	}
	return wd
}

func hasItem(dir, name string) bool {
	_, err := os.Stat(filepath.Join(dir, name))
	return err == nil
}

func readRuntimeUIPort(dataDir string) int {
	b, err := os.ReadFile(filepath.Join(dataDir, "ui_port.txt"))
	if err != nil {
		return 20312
	}
	if p, err := strconv.Atoi(strings.TrimSpace(string(b))); err == nil && p >= 1024 && p <= 65535 {
		return p
	}
	return 20312
}

func main() {
	dataDirFlag := flag.String("data-dir", "", "Thư mục lưu dữ liệu")
	httpPortFlag := flag.Int("http-port", -1, "Cổng HTTP UI")
	tcpPortFlag := flag.Int("tcp-port", -1, "Cổng IPC TCP")
	noBrowser := flag.Bool("no-browser", false, "Không tự mở cửa sổ giao diện")
	noTray := flag.Bool("no-tray", false, "Không tạo biểu tượng khay hệ thống")
	noMutex := flag.Bool("no-mutex", false, "Bỏ qua kiểm tra chạy trùng")
	minimized := flag.Bool("minimized", false, "Chạy ngầm dưới khay hệ thống")
	testMode := flag.Bool("test-mode", false, "Chế độ kiểm thử")
	flag.Parse()

	if *testMode {
		*noBrowser, *noTray, *noMutex = true, true, true
	}
	if *minimized {
		*noBrowser = true
	}

	baseDir := resolveBaseDir()
	dataDir := strings.TrimSpace(*dataDirFlag)
	if dataDir == "" {
		dataDir = filepath.Join(baseDir, "data")
	}

	if !*noMutex {
		hMutex, acquired, err := launcher.AcquireSingleInstance("Local\\AutoGiamSM_GoQLTK_Instance")
		if err == nil && !acquired {
			if !*noBrowser {
				p := readRuntimeUIPort(dataDir)
				_ = launcher.OpenAppWindow(fmt.Sprintf("http://127.0.0.1:%d", p))
			}
			return
		}
		defer launcher.ReleaseSingleInstance(hMutex)
	}

	app := NewApp()
	if err := app.Startup(dataDir, *tcpPortFlag); err != nil {
		log.Fatalf("Khởi động thất bại: %v", err)
	}
	defer app.Shutdown()

	uiPort := *httpPortFlag
	if uiPort < 0 {
		uiPort = app.store.GetSettings().UIPort
	}
	ln, err := net.Listen("tcp", fmt.Sprintf("127.0.0.1:%d", uiPort))
	if err != nil && uiPort > 0 {
		ln, err = net.Listen("tcp", "127.0.0.1:0")
	}
	if err != nil {
		log.Fatalf("Không mở được cổng UI: %v", err)
	}
	app.httpPort = ln.Addr().(*net.TCPAddr).Port
	_ = os.WriteFile(filepath.Join(dataDir, "ui_port.txt"), []byte(strconv.Itoa(app.httpPort)), 0o600)

	subFS, err := fs.Sub(frontendAssets, "frontend")
	if err != nil {
		log.Fatalf("Lỗi đọc frontend nhúng: %v", err)
	}
	srv := &http.Server{
		Handler:           app.buildHTTPHandler(subFS),
		ReadHeaderTimeout: 5 * time.Second,
	}
	go func() {
		if err := srv.Serve(ln); err != nil && err != http.ErrServerClosed {
			log.Printf("HTTP lỗi: %v", err)
		}
	}()

	uiURL := fmt.Sprintf("http://127.0.0.1:%d", app.httpPort)
	if !*noBrowser {
		_ = launcher.OpenAppWindow(uiURL)
	}

	sigCh := make(chan os.Signal, 1)
	signal.Notify(sigCh, os.Interrupt, syscall.SIGTERM)
	go func() {
		<-sigCh
		launcher.RequestTrayQuit()
	}()

	iconPath := filepath.Join(dataDir, "app.ico")
	if len(appIconBytes) > 0 {
		_ = os.WriteFile(iconPath, appIconBytes, 0o600)
	}

	if !*noTray {
		launcher.RunTrayLoop(launcher.TrayCallbacks{
			Tooltip:   "Auto Giảm SM — QLTK",
			IconPath:  iconPath,
			OnOpenUI:  func() { _ = launcher.OpenAppWindow(uiURL) },
			OnShowAll: func() { app.mgr.SetWindowVisibility(nil, true) },
			OnHideAll: func() { app.mgr.SetWindowVisibility(nil, false) },
			OnExit: func() {
				ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
				defer cancel()
				_ = srv.Shutdown(ctx)
			},
		})
	} else {
		<-sigCh
		ctx, cancel := context.WithTimeout(context.Background(), 2*time.Second)
		defer cancel()
		_ = srv.Shutdown(ctx)
	}
}
