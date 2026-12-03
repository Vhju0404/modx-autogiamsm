# HƯỚNG DẪN SỬ DỤNG — AUTO GIẢM SỨC MẠNH 24/7 (MOD X · H TEAM)

## 1. Khởi chạy nhanh
1. Giải nén file `ModX_HTeam_AutoGiamSM_Public.zip` vào một thư mục riêng (tránh thư mục có dấu tiếng Việt quá sâu).
2. Chạy `AutoGiamSM.exe`. Trình duyệt giao diện QLTK sẽ tự mở tại `http://127.0.0.1:20312` (nếu đóng nhầm, bấm đúp biểu tượng ở khay hệ thống gần đồng hồ để mở lại).
3. Dữ liệu tài khoản được mã hóa lưu trong thư mục `data\accounts.vault` ngay cạnh file `.exe`.

## 2. Nhập tài khoản & phân vai trò
- Chọn **Vai trò** ở khung bên phải:
  - **Acc Kẹp (`kep`):** tối đa 14 acc Namek có chiêu Trị thương (dùng cho chế độ Namek hồi sinh) hoặc 1–2 acc làm mỏ neo giữ khu (dùng cho chế độ Yardat 1 HP).
  - **Giảm SM (`victim`):** acc cần giảm sức mạnh. Có thể đặt **Mốc SM** dừng riêng cho từng acc (`0` = giảm liên tục).
- Có thể thêm từng acc, nhập file `.txt` (**Thêm File**), hoặc bấm **Dán List** trên thanh bảng để dán trực tiếp định dạng:
  ```text
  taikhoan1|matkhau1|sv7
  taikhoan2|matkhau2|sv7|ip:port:user:pass
  ```
- Thanh chọn nhanh trên bảng: **Chọn Kẹp**, **Chọn Giảm**, **Đổi SV** (đổi server hàng loạt cho acc đã tick), **Xóa Proxy**.

## 3. Chọn chế độ giảm SM & lấy tọa độ đứng
Trên thanh ngang màu tối ngay dưới thẻ KPI:
1. Chọn **Map Tương Lai** (M92..M103), nhập **Khu cố định** và chọn 1 trong 2 chế độ:
   - **1. Giảm bằng Namek HS (`kep_revive`):** Acc Giảm SM chết nằm im tại chỗ chờ dàn Acc Kẹp hồi sinh tuần tự.
   - **2. Giảm bằng Yardat (`home_tele`):** Acc Giảm SM chết tự về nhà giữ **1 HP** (không ăn đùi gà), tự mặc cải trang Yardat và tele sang Acc Kẹp ngay lập tức.
2. Bấm **Áp dụng**.
3. Sau khi mở game và cho nhân vật đứng đúng vị trí mong muốn:
   - Bấm **Lấy TĐ Kẹp** để lưu tọa độ đứng cho dàn Acc Kẹp (đồng bộ luôn Map & Khu hiện tại).
   - Bấm **Lấy TĐ Giảm** để lưu tọa độ đứng cho Acc Giảm SM.

## 4. Cài đặt 24/7, VPS, Auto Captcha, Proxy & Server
Bấm các nút trên thanh trên cùng (`Acc Kẹp`, `Giảm SM`, `VPS & Proxy`, `Captcha · SV`) để mở bảng cài đặt 4 tab:
- **Tab Acc Kẹp:** cấu hình chống AFK (`wiggle`/`jump`), tự ăn đậu < 25%, **tự xin đậu bang** khi còn ≤ 2 đậu, **tự né Boss/PK** trong khu cố định (tạm né 40s rồi tự quay lại), tự mặc Yardat & qua nhanh tàu TL.
- **Tab Acc Giảm SM:** cấu hình mốc SM dừng chung, tự nhặt lại vàng rơi, tự áp sát quái khi chưa bị cắn (không đánh quái), và **Về nhà nếu mất Kẹp (s)** (tránh nằm chờ vô hạn khi dàn Kẹp cùng rớt mạng).
- **Tab VPS & Proxy:**
  - Bật **Màn hình đen** hoặc **Giảm đồ họa** (hoặc **Headless `-batchmode -nographics`** cho VPS không cần xem hình) để giảm mạnh CPU/RAM khi treo 15 tab.
  - Đặt **Max Tabs** nếu muốn giới hạn số tab mở đồng thời; bật **Tự đóng tab khi bảo trì & dò NRO 60s** để VPS tự nghỉ khi server bảo trì và tự mở lại ngay khi server mở.
  - Dán danh sách Proxy → bấm **Check Live/Die** để lọc proxy sống kèm ping thật tới NRO → bấm **Gán acc đã tick** hoặc **Gán tất cả**.
- **Tab Captcha · SV · Tele:**
  - **Auto Captcha 24/7:** bật mặc định dùng `https://antibug.online/api/solve-text` (hoặc nhập URL + API Key riêng) rồi bấm **Kiểm tra Key** (không tốn lượt giải).
  - **Telegram:** nhập Bot Token + Chat ID, bấm **Test gửi** để nhận cảnh báo khi đạt mốc SM, bảo trì, lỗi đăng nhập hoặc lỗi Captcha.
  - **Máy chủ NRO:** có sẵn 21 cụm chính thức Teamobi; có thể thêm/sửa IP:Port tùy chỉnh hoặc bấm **Khôi phục 21 SV gốc**.

## 5. Lệnh chat nhanh trong game
- `gsm` / `gsm on` / `gsm off`: bật/tắt auto nhanh trên tab đó.
- `hud`: ẩn/hiện bảng HUD thông số nhân vật.
- `yardat`: mặc ngay cải trang Yardat trong hành trang.
- `tdg 2.0`: chỉnh tốc độ game (`1.0` đến `3.0`).
- `gsmmap 92`: di chuyển nhanh tới map Tương Lai chỉ định.
