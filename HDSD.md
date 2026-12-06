# Hướng Dẫn Sử Dụng — Auto Giảm Sức Mạnh v2.5.0

## 1. Khởi chạy
- Mở `AutoGiamSM.exe`. Giao diện điều khiển mở tự động tại `http://127.0.0.1:20312` (Hub IPC: `20311`).
- Nếu đóng cửa sổ trình duyệt, bấm biểu tượng dưới khay hệ thống (System Tray) để mở lại.

## 2. Thiết lập đội hình (14 Kẹp + 1 Giảm SM)
1. Nhập hoặc **Dán List** (`user|pass|sv7` hoặc `user|pass|sv7|ip:port:u:p`).
2. Gán vai trò **Acc Kẹp** cho dàn Namek có kỹ năng Trị thương, và **Giảm SM** cho tài khoản mục tiêu.
3. Chọn **Map TL** + **Khu** cố định và 1 trong 2 chế độ:
   - **Namek HS**: Chết nằm im chờ dàn Kẹp hồi sinh tuần tự.
   - **Yardat (1 HP)**: Chết về nhà giữ 1 HP rồi tele Yardat sang khu ngay.

## 3. Chọn chế độ chạy
- Bấm **Bắt Đầu** → chọn:
  - **[1] 👁 Chạy hiện tab**: Dùng client `.NET 10` (`game\NroClient250.exe`) để kiểm tra map / bấm **Lấy TĐ Kẹp** và **Lấy TĐ Giảm**.
  - **[2] 👻 Chạy ẩn tab**: Dùng engine Rust Multi-Session (`game\nro-swarm.exe`), gộp cả dàn vào 1 tiến trình ~1 MB/acc.

## 4. Lưu ý Proxy & VPS
- Khuyến nghị tối đa 4–5 tài khoản / 1 proxy IPv4 sạch để tránh giới hạn kết nối TeaMobi.
- Bật **Tự đóng tab khi bảo trì** để QLTK tự dừng toàn bộ phiên khi server bảo trì và tự bật lại sau khi bắt tay `cmd -27` thành công.
