# MOD X · H TEAM — Auto Giảm Sức Mạnh 24/7

Hệ thống **QLTK Go Native + Web UI + Client Mod C# Unity** chuyên dụng cho treo giảm Sức Mạnh 24/7 trên PC & VPS (tương thích Windows Server 2012 R2 / Windows 10 / Windows 11).

## Tính năng chính
- **2 chế độ giảm SM tách biệt (KHÔNG đánh quái & tự nhặt lại vàng rơi):**
  1. **Giảm bằng 14 Acc Kẹp Namek hồi sinh tuần tự (`kep_revive`):** điều phối lượt hồi sinh vòng tròn qua IPC, không spam trùng cooldown, có fallback tự về nhà nếu mất sạch Kẹp quá ngưỡng cấu hình.
  2. **Giảm bằng Cải trang Yardat 1 HP (`home_tele`):** chết về nhà giữ nguyên 1 HP (không ăn đùi gà), tự mặc Yardat + tự kết bạn toàn dàn Kẹp + tele đa mỏ neo quay lại khu ngay lập tức.
- **Auto Captcha 24/7:** bắt ảnh PNG gốc ngay tại `Controller case -85`, gửi về QLTK Go giải HTTPS hiện đại (mặc định `https://antibug.online/api/solve-text`, hỗ trợ URL & API Key tùy chỉnh + nút kiểm tra Key không tốn lượt) rồi gõ từng ký tự vào game.
- **Tự xử lý Bảo trì & Chống treo tab:** gặp bảo trì tự đóng toàn bộ tab cho VPS nghỉ, dò bắt tay NRO (`cmd -27`) mỗi 60 giây rồi tự mở lại dàn acc; watchdog tự kill & khởi động lại tab game bị treo mất IPC > 45s.
- **An toàn thực chiến:** Acc Kẹp tự ăn đậu + tự xin đậu bang định kỳ khi còn ≤ 2 đậu; tự né Boss / người chơi PK thù địch trong khu cố định (tạm né 40s rồi tự quay lại).
- **Tối ưu VPS đa tab:** hỗ trợ Headless (`-batchmode -nographics`), Màn hình đen cắt render, Giảm đồ họa khi chạy nền, giới hạn `MaxTabs`, Xếp lưới tự động, Ẩn/Hiện tab & giải phóng RAM (`EmptyWorkingSet`).
- **21 cụm Server chuẩn Teamobi + Server tùy chỉnh:** hỗ trợ thêm/sửa/xóa IP:Port và khôi phục mặc định ngay trên Web UI.
- **Kiểm tra Proxy HTTP/SOCKS5 live/die + ping thật** tới server NRO, gán xoay vòng theo acc đã tick hoặc toàn bộ, dán list acc nhanh, cảnh báo Telegram & chế độ Che TK (Privacy Mode).
- **Bảo mật:** mã hóa danh sách tài khoản bằng DPAPI + AES-256-GCM (`AGSM v2`), truyền mật khẩu qua IPC localhost `auth_init` (không lộ trên dòng lệnh), tự ẩn secret trong log.

## Cấu trúc dự án
- `main.go`, `app.go`, `app_http.go`, `app_http_extra.go`: QLTK Go Native, HTTP API, SSE realtime & System Tray.
- `internal/model`, `internal/store`: cấu hình, 21 cụm server + `servers.json`, kho lưu trữ mã hóa `accounts.vault`.
- `internal/manager`, `internal/hub`, `internal/launcher`: điều phối đội hình Kẹp/Giảm, Auto Captcha, dò Bảo trì 60s, watchdog treo/crash, quản lý cửa sổ & Job Object.
- `internal/captcha`, `internal/proxy`, `internal/notify`: giải/kiểm tra Captcha, check Proxy HTTP/SOCKS5, cảnh báo Telegram.
- `frontend/`: giao diện Web UI gọn nhẹ nhúng trực tiếp vào file `.exe`.
- `client/AssemblyCSharp/Mod/PowerDrop/`: Client Mod Unity C# (.NET 3.5).

## Build & Đóng gói
Yêu cầu: Visual Studio Build Tools (MSBuild) và Go 1.20.14 (cho tương thích Windows Server 2012 R2).

```bat
build.bat
pack_release.bat
```

File phát hành sạch nằm tại `release\ModX_HTeam_AutoGiamSM_Public.zip`. Xem chi tiết cách dùng trong [HDSD.md](HDSD.md).
