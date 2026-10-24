# VnFinance Terminal (Local Desktop Application)

> **Phần mềm chuyên nghiệp chạy 100% trên Local (Windows Desktop) - Bóc tách Báo cáo tài chính & Tải dữ liệu 5 năm (Năm/Quý) theo Chuẩn mực Kế toán Thông tư 200/2014/TT-BTC.**

---

## 🖥 Giao Diện Chuyên Nghiệp (Tabs & Tables)

Phần mềm được thiết kế theo phong cách **Fintech Dark Theme** (Bloomberg / TradingView / Refinitiv), chia bố cục rõ ràng thành **4 Tab chức năng chính**:

```mermaid
flowchart TD
    App["VnFinance Desktop Terminal (.NET 8 Windows)"]
    App --> Tab1["Tab 1: 📄 Bóc Tách PDF BCTC (TT 200)"]
    App --> Tab2["Tab 2: 📊 Báo Cáo Tài Chính 5 Năm / 20 Quý"]
    App --> Tab3["Tab 3: 📈 Chỉ Số Tài Chính & DuPont 5 Năm"]
    App --> Tab4["Tab 4: 💾 Quản Lý Dữ Liệu & Xuất File"]

    Tab1 --> Sub1["Duyệt file PDF / Nạp mẫu FPT -> Bóc tách Mã 100..440 -> Thẻ kiểm định cân đối (Tài sản = Nguồn vốn)"]
    Tab2 --> Sub2["So sánh song song 5 năm (2019-2023) hoặc 20 quý: Bảng CĐKT (B01), KQKD (B02), LCTT (B03)"]
    Tab3 --> Sub3["Bảng chỉ số 5 năm: ROE, ROA, Biên LN, Thanh khoản, Đòn bẩy, DuPont 3 nhân tố, Thang điểm Altman Z-Score"]
    Tab4 --> Sub4["Lưu trữ SQLite nội bộ (vnfinance_data.db) -> Xuất 1-click sang Excel/CSV & JSON"]
```

---

## ⚡ Các Tính Năng Nổi Bật

### 1. Bóc Tách PDF Chuẩn Thông Tư 200/2014/TT-BTC
* Chọn bất kỳ file PDF BCTC nào từ máy tính (nút **Duyệt...** hoặc kéo thả).
* Tự động nhận diện cấu trúc trang, bảng mã tiếng Việt, và bóc tách từng dòng chỉ tiêu theo số hiệu mã chuẩn:
  * **Mã 100**: Tài sản ngắn hạn (Tiền 110, ĐTTC 120, Phải thu 130, Hàng tồn kho 140)
  * **Mã 200**: Tài sản dài hạn (TSCĐ 220...)
  * **Mã 270**: Tổng cộng tài sản ($100 + 200$)
  * **Mã 300**: Nợ phải trả (Nợ ngắn hạn 310, Vay ngắn hạn 320, Nợ dài hạn 330)
  * **Mã 400**: Vốn chủ sở hữu (Vốn góp 411, LN chưa phân phối 421)
  * **Mã 440**: Tổng cộng nguồn vốn ($300 + 400$)
* **Thẻ Kiểm Định Kế Toán (Audit Verdict)**: Tự động tính chênh lệch và hiển thị kết quả kiểm định cân đối kế toán tức thì.

### 2. Tải Dữ Liệu 5 Năm Gần Nhất (2019 – 2023) & 20 Quý
* Hỗ trợ tải toàn diện chuỗi thời gian cho các doanh nghiệp niêm yết (FPT, VNM, HPG, MWG, VCB, VIC, VHM, MSN...).
* **Bảng so sánh 5 năm đa cột**: Hiển thị song song giá trị từng năm (2019, 2020, 2021, 2022, 2023) và tự động tính **Tỷ lệ tăng trưởng 5 năm** ($+$% Tăng / $-$% Giảm).
* Đầy đủ cả 3 báo cáo:
  * Bảng Cân Đối Kế Toán (Mẫu số B 01 - DN)
  * Báo Cáo Kết Quả Hoạt Động Kinh Doanh (Mẫu số B 02 - DN)
  * Báo Cáo Lưu Chuyển Tiền Tệ (Mẫu số B 03 - DN)

### 3. Phân Tích Chỉ Số Tài Chính & Mô Hình Định Lượng
* Thẻ số liệu nổi bật: ROE trung bình, ROA, Thanh toán hiện hành, Điểm Z-Score.
* **Mô hình DuPont 3 yếu tố**: Phân rã ROE thành:
  $$\text{ROE} = \text{Biên Lợi Nhuận Ròng} \times \text{Vòng Quay Tài Sản} \times \text{Đòn Bẩy Tài Chính}$$
* **Mô hình Altman Z-Score**: Đánh giá nguy cơ phá sản và rủi ro tài chính (Vùng Xanh: An toàn, Vùng Xám: Cảnh báo, Vùng Đỏ: Rủi ro cao).

### 5. Cơ Chế Bỏ Qua File Cũ & Nối Tiếp BCTC Mới (Incremental Checkpointing)
* **Bảng `processed_files` trong SQLite**: Tự động lưu mã băm **SHA-256** của từng file PDF đã bóc tách thành công cùng dung lượng và thời gian xử lý.
* **Tự động bỏ qua (Deduplication)**: Khi quét lại thư mục hoặc cập nhật thị trường, hệ thống kiểm tra mã băm SHA-256; file nào đã có sẽ **TỰ ĐỘNG BỎ QUA** mà không tốn tài nguyên xử lý lại.
* **Nối tiếp tự động (Append Mode)**: Khi doanh nghiệp công bố BCTC quý/năm mới (ví dụ: Q1/2024, Q2/2024...), phần mềm chỉ bóc tách tệp mới đó và **tự động ghép nối tiếp** vào chuỗi thời gian đã có sẵn trong cơ sở dữ liệu SQLite, giúp dữ liệu luôn cập nhật liên tục cho dự án `vn stock data`.

---

## 🚀 Cách Chạy Phần Mềm

### Cách 1: Chạy trực tiếp qua file kích hoạt (Khuyên dùng)
Nhấp đúp chuột vào file:
👉 **[`Chay_Phan_Mem.bat`](file:///C:/Users/user/.gemini/antigravity/scratch/VnFinanceExtractor/Chay_Phan_Mem.bat)** ngay trong thư mục dự án.

### Cách 2: Chạy trực tiếp file Thực Thi (.exe)
Khởi động file:
👉 [`VnFinanceExtractor.Desktop.exe`](file:///C:/Users/user/.gemini/antigravity/scratch/VnFinanceExtractor/src/VnFinanceExtractor.Desktop/bin/Debug/net8.0-windows/VnFinanceExtractor.Desktop.exe)

### Cách 3: Chạy bằng lệnh qua terminal
```bash
dotnet run --project src/VnFinanceExtractor.Desktop/VnFinanceExtractor.Desktop.csproj
```
