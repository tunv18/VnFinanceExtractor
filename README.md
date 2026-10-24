# VnFinance Terminal (Local Desktop Application)

> **Phần mềm chạy 100% trên máy tính (Windows Desktop/WPF) — Tải, số hóa và phân tích BCTC chuẩn Thông tư 200/2014/TT-BTC.**
> Chỉ tải các mã có trong `symbols_whatlists.txt`, dữ liệu lưu ngay cạnh chương trình trong thư mục `data/`.

---

## 1. Ba nút tải báo cáo tài chính

| Nút | Nội dung tải | Khi nào dùng |
|---|---|---|
| **⬇ TẢI BCTC 8 QUÝ** *(khuyên dùng)* | BCTC Quý: 8 quý gần nhất đã kết thúc kỳ | Phân tích ngắn hạn, theo dõi xu hướng 2 năm gần nhất |
| **⬇ TẢI BCTC 5 NĂM** | Báo cáo năm (đã kiểm toán) của 5 năm gần nhất | Phân tích dài hạn, định giá, DuPont 5 năm |
| **⬇ TẢI TOÀN BỘ LỊCH SỬ** | Quét từ năm 2009 tới nay: 4 quý + cả năm cho mỗi năm | Làm dữ liệu nền cho `vn stock data`, backtest |

Cả ba nút:
* Chỉ xử lý các mã trong **`symbols_whatlists.txt`** (mỗi dòng một mã). File trống ⇒ **không tải gì cả** (hiện hướng dẫn thay vì tự dùng danh sách khác).
* Chạy **đa luồng**, kỳ nào đã có trong SQLite thì **bỏ qua** (incremental).
* **Tự động số hóa mọi tệp PDF** đang nằm trong `data/downloads/` trước khi tải dữ liệu mới.
* Xuất Excel chuỗi kỳ cho từng mã: `data/extracted/bctc_quy/<MÃ>_BCTC_DayDu_Quy.xlsx` và `.../bctc_nam/<MÃ>_BCTC_DayDu_Nam.xlsx`.

## 2. Tự động tải theo mùa báo cáo tài chính

BCTC chỉ được công bố trong các khoảng mùa cố định, nên phần mềm chỉ tải khi có khả năng có báo cáo mới:

| Kỳ | Mở cửa sổ | Hạn công bố | Đóng cửa sổ |
|---|---|---|---|
| Quý 1 | 10/04 | 20/04 | 20/05 |
| Bán niên (Q2) | 10/07 | 30/07 | 29/08 |
| Quý 3 | 10/10 | 20/10 | 19/11 |
| Quý 4 + BCTC Năm | 05/01 năm sau | 30/01 – 30/03 năm sau | 29/04 năm sau |

* **Trong mùa**: tự động tải kỳ mới nhất cho cả danh mục, kiểm tra lại mỗi 6 giờ (có ghi mốc thời gian, không tải lặp liên tục).
* **Ngoài mùa**: tự động **bỏ qua** hoàn toàn (không gọi API), hiển thị lần chạy kế tiếp ở sidebar.
* **Sau hạn nhưng còn cửa sổ**: vẫn quét để bắt các mã **nộp chậm / nộp bù**.
* Bảng **“MÃ NỘP CHẬM / NỘP BÙ BCTC”** trên Tổng quan liệt kê từng mã chưa có BCTC kỳ đã tới hạn, số ngày trễ và hạn nộp.

## 3. Số hóa PDF tự động

* PDF tải về `data/downloads/bctc_nam` và `data/downloads/bctc_quy` được bóc tách, chuẩn hóa vị trí chỉ tiêu, kiểm định cân đối, tính chỉ số và ghi vào SQLite (`data/extracted/vnfinance_data.db`).
* Mã và kỳ được xác định từ tên tệp (`<MÃ>_Q<n>_<Năm>.pdf`), ưu tiên hơn metadata trong file — tránh nhận nhầm kỳ.
* PDF **bản scan không có text layer**: báo rõ “cần OCR”, **không** sinh số liệu thay thế.
* Tab **Số hóa PDF** cho phép chạy lại thủ công cho một tệp hoặc toàn bộ thư mục.

## 4. Giao diện

Sidebar 5 màn hình: **Tổng quan & Tải BCTC**, **Báo cáo tài chính** (B01/B02/B03 theo kỳ), **Chỉ số & DuPont**, **Số hóa PDF**, **Nhật ký & Dữ liệu** (xuất Excel/CSV/JSON, lịch sử các lần tải).

## 5. Vị trí dữ liệu trên máy

```
data/
├── downloads/         PDF gốc tải về (bctc_nam, bctc_quy)
└── extracted/         SQLite + Excel + CSV/JSON xuất ra
    ├── vnfinance_data.db
    ├── bctc_quy/      Excel chuỗi kỳ quý
    ├── bctc_nam/      Excel chuỗi kỳ năm
    └── auto_sync_stamp.txt
```

`storage_settings.json` cho phép đổi `BaseDirectory` sang ổ/thư mục khác; biến môi trường `VNFINANCE_DATA_DIR`, `VNFINANCE_DOWNLOADS_DIR`, `VNFINANCE_EXTRACTED_DIR` được ưu tiên hơn.

## 6. Cách chạy

**Cách 1 — file kích hoạt (khuyên dùng):** nhấp đúp **`Chay_Phan_Mem.bat`** (tự build lần đầu nếu chưa có bản biên dịch).

**Cách 2 — dòng lệnh:**
```bash
dotnet run --project src/VnFinanceExtractor.Desktop/VnFinanceExtractor.Desktop.csproj
```

**CLI (dùng chung lõi tải dữ liệu):**
```bash
dotnet run --project src/VnFinanceExtractor.Cli -- 8q        # 8 quý gần nhất
dotnet run --project src/VnFinanceExtractor.Cli -- 5y        # 5 năm gần nhất
dotnet run --project src/VnFinanceExtractor.Cli -- full      # toàn bộ lịch sử
dotnet run --project src/VnFinanceExtractor.Cli -- season    # tự động theo mùa BCTC
dotnet run --project src/VnFinanceExtractor.Cli -- late      # mã nộp chậm / nộp bù
dotnet run --project src/VnFinanceExtractor.Cli -- digitalize # số hóa PDF đã tải
```
