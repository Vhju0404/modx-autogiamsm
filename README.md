# MOD X · H-TEAM — Auto Giảm Sức Mạnh v2.5.0 (Clean-Room Hybrid)

Công cụ QLTK điều phối **14 Acc Kẹp Namek + 1 Acc Giảm SM** trên nền tảng **Clean-Room v2.5.0** (Go QLTK + Rust Tokio IOCP Multi-Session `nro-swarm.exe` + `.NET 10` Win32 `NroClient250.exe`), không dùng bản game Unity cũ, không thư viện bên thứ ba.

## Kiến trúc Lai v2.5.0 (2 Chế Độ Khởi Chạy)

Khi bấm **Bắt Đầu**, chọn trực tiếp 1 trong 2 chế độ:
- **[1] 👁 Chạy hiện tab (`.NET 10` Native)**: Mở cửa sổ `game\NroClient250.exe` nhẹ (~25–45 MB/tab), tiện lấy tọa độ X,Y và theo dõi trực tiếp.
- **[2] 👻 Chạy ẩn tab (`Rust Multi-Session`)**: Dồn toàn bộ 14 Acc Kẹp + Acc Giảm SM vào 1 tiến trình `game\nro-swarm.exe` (~0.5–1.5 MB/acc, 0 cửa sổ, 0 GDI, chạy 24/7 cực nhẹ VPS).

## Tính năng cốt lõi

- **2 chế độ giảm SM tách biệt**:
  1. **Namek HS (`kep_revive`)**: Acc Giảm SM đứng im cho quái hạ gục, 14 Acc Kẹp Namek luân phiên hồi sinh theo hàng đợi Round-Robin từ Go Hub (không spam trùng cooldown).
  2. **Yardat 1 HP (`home_tele`)**: Về nhà giữ nguyên 1 HP (không ăn đùi gà), tự mặc Yardat + dịch chuyển thẳng sang khu các Acc Kẹp.
- **Điều phối an toàn 24/7**: Tự né Boss / PK thù địch tại khu cố định (tạm lánh 40s rồi quay lại), tự dò bảo trì server NRO bằng bắt tay `cmd -27` mỗi 60s, tự giải Captcha và cảnh báo Telegram.
- **An toàn thông tin**: Mật khẩu mã hóa DPAPI cục bộ trong `data/`, không truyền mật khẩu qua tham số dòng lệnh.

## Hướng dẫn nhanh

1. Giải nén thư mục phát hành, chạy `AutoGiamSM.exe` (Web UI mở tại `http://127.0.0.1:20312`).
2. Thêm danh sách Acc Kẹp (`kep`) và Acc Giảm SM (`victim`), chọn Map Tương Lai + Khu cố định.
3. Bấm **Bắt Đầu** → chọn **Hiện tab** để lấy tọa độ (nếu cần) hoặc **Ẩn tab (Rust Swarm)** để treo 24/7.
4. Hỗ trợ & cấp Proxy chuẩn: nhắn Zalo `0961 114 489` hoặc xem [antibug.online](https://antibug.online).
