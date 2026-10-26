# VnFinance Terminal (Local Desktop Application)

> **Phần mềm Windows Desktop/WPF — tải dữ liệu bảng BCTC CafeF, lưu và phân tích theo nguồn/kiểm định.**
> Chỉ tải các mã có trong `symbols_whatlists.txt`, dữ liệu lưu theo từng mã trong thư mục `data/`.

---

## 1. Hai nút cập nhật và ô tìm mã

| Nút | Nội dung tải | Khi nào dùng |
|---|---|---|
| **⬇ TẢI BCTC 8 QUÝ** *(khuyên dùng)* | BCTC Quý: 8 quý gần nhất đã kết thúc kỳ | Phân tích ngắn hạn, theo dõi xu hướng 2 năm gần nhất |
| **⬇ TẢI BCTC 5 NĂM** | Báo cáo năm (đã kiểm toán) của 5 năm gần nhất | Phân tích dài hạn, định giá, DuPont 5 năm |
| **⬇ TẢI TOÀN BỘ LỊCH SỬ** | Quét từ năm 2009 tới nay: 4 quý + cả năm cho mỗi năm | Làm dữ liệu nền cho `vn stock data`, backtest |

Cập nhật danh mục và tải theo mã chỉ tải trong phạm vi 8 quý / 5 năm. **Tải full đã ẩn và vô hiệu hóa trên giao diện**, kể cả lựa chọn trong tải theo mã. CLI `full` vẫn là lệnh nâng cao phải gọi tường minh. Ô tìm mã hỗ trợ gõ mã và Enter để xem dữ liệu, không tự tải lịch sử.

Các thao tác tải:
* Chỉ xử lý các mã trong **`symbols_whatlists.txt`** (mỗi dòng một mã). File trống ⇒ **không tải gì cả** (hiện hướng dẫn thay vì tự dùng danh sách khác).
* Chạy **đa luồng**, kỳ nào đã có trong SQLite thì **bỏ qua** (incremental).
* Nút cập nhật chỉ lấy bảng CafeF và đối chiếu VNDIRECT, lưu SQLite/Excel. PDF do người dùng tự tải nếu cần và chọn xử lý thủ công; không phải đầu vào của lượt cập nhật bảng.
* Xuất Excel chuỗi kỳ cho từng mã: `data/extracted/bctc_quy/<MÃ>/` và `data/extracted/bctc_nam/<MÃ>/`. SQLite vẫn dùng chung; không tự di chuyển/xóa dữ liệu cũ.

## 2. Tự động tải theo mùa báo cáo tài chính

Phần mềm ưu tiên quét trong các cửa sổ công bố dưới đây. Đây là lịch vận hành mặc định, không bảo đảm mọi doanh nghiệp công bố cùng ngày:

| Kỳ | Mở cửa sổ | Hạn công bố | Đóng cửa sổ |
|---|---|---|---|
| Quý 1 | 10/04 | 20/04 | 20/05 |
| Bán niên (Q2) | 10/07 | 30/07 | 29/08 |
| Quý 3 | 10/10 | 20/10 | 19/11 |
| Quý 4 + BCTC Năm | 05/01 năm sau | 30/01 – 30/03 năm sau | 29/04 năm sau |

* **Trong mùa**: quét các kỳ đang công bố và những mã/kỳ còn thiếu, mỗi 6 giờ. Xét đồng thời báo cáo năm và Q1 khi cửa sổ chồng nhau; không đợi tới hạn mới bắt đầu tìm.
* **Ngoài mùa**: bỏ quét danh mục đã đủ dữ liệu; chỉ tìm những mã/kỳ quá hạn còn thiếu, mỗi 24 giờ. Phạm vi tự động luôn giới hạn trong 8 quý và 5 năm; không chuyển sang full. Mốc quét được lưu để khởi động lại không quét dồn.
* **Nộp chậm / nộp bù**: tiếp tục kiểm tra trong phạm vi mặc định cho đến khi nhận được các bảng BCTC của kỳ đó. Lỗi nguồn được báo riêng và thử lại sau 1 giờ; lỗi kết nối không đồng nghĩa doanh nghiệp chưa công bố.
* Bảng **“MÃ NỘP CHẬM / NỘP BÙ BCTC”** trên Tổng quan liệt kê từng mã chưa có BCTC kỳ đã tới hạn, số ngày trễ và hạn nộp.

## 3. PDF tùy chọn, do người dùng tải thủ công

PDF không được ứng dụng tự tìm hoặc tải trong lượt cập nhật. Khi cần đối chiếu thuyết minh/kiểm toán, người dùng tải file từ nguồn công bố rồi chọn **Số hóa PDF đã chọn** hoặc **Quét thư mục PDF đã tải**. Không có watcher/OCR tự chạy khi khởi động hoặc tải bảng CafeF. Dữ liệu PDF cũ được giữ để đối chiếu; khi đổi sang bảng CafeF, bản dữ liệu cũ được sao lưu và các ô nhập tay có xác nhận được bảo vệ.

## 4. Giao diện

Sidebar 5 màn hình: **Tổng quan & Tải BCTC**, **Báo cáo tài chính** (B01/B02/B03 theo kỳ), **Chỉ số & DuPont**, **Số hóa PDF**, **Nhật ký & Dữ liệu** (xuất Excel/CSV/JSON, lịch sử các lần tải).

## 5. Vị trí dữ liệu trên máy

```
data/
├── download/
│   ├── bctc_quy/FPT/   PDF báo cáo quý gốc theo mã
│   └── bctc_nam/FPT/   PDF báo cáo năm gốc theo mã
├── extracted/
│   ├── bctc_quy/FPT/   Excel/CSV/JSON đã bóc tách theo mã
│   ├── bctc_nam/FPT/   Excel/CSV/JSON đã bóc tách theo mã
│   └── vnfinance_data.db  SQLite dùng chung và checkpoint hiện hữu
├── downloads/         Dữ liệu cũ vẫn được đọc, không tự di chuyển/xóa
└── table_scan_state.json Lịch kiểm tra nguồn bảng theo mã/kỳ còn thiếu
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
dotnet run --project src/VnFinanceExtractor.Cli -- season    # một lượt quét mùa / mã nộp chậm
dotnet run --project src/VnFinanceExtractor.Cli -- watch     # theo dõi kỳ bảng còn thiếu theo lịch thông minh
dotnet run --project src/VnFinanceExtractor.Cli -- late      # mã nộp chậm / nộp bù
dotnet run --project src/VnFinanceExtractor.Cli -- digitalize # số hóa PDF đã tải
```

## Nguồn bảng và PDF thủ công

Hai nút cập nhật, `8q`, `5y`, `full`, `season` và `watch` chỉ lấy dữ liệu bảng CafeF và đối chiếu VNDIRECT. Không tìm/tải PDF hoặc chạy OCR khi nguồn bảng thiếu hay gặp lỗi. Kỳ thiếu được ghi lại để bổ sung nguồn bảng ở lượt tiếp theo. Không sinh số liệu, tên hãng kiểm toán hoặc ý kiến kiểm toán để lấp dữ liệu trống.

PDF do người dùng tự tải từ nguồn công bố nếu cần đối chiếu, rồi chọn xử lý tại tab Số hóa PDF. Kiểm thử nghiệp vụ PDF dùng tài liệu thật qua `VNFINANCE_TEST_PDF`; khi chưa có tài liệu thì bỏ qua, không tạo PDF mẫu. Dữ liệu bảng và PDF thủ công cùng lưu trong SQLite nhưng giữ nguồn, đơn vị, phạm vi và trạng thái xác minh riêng.

Cần giữ ứng dụng hoặc tiến trình CLI `watch` đang chạy để lịch cập nhật bảng hoạt động; chưa cài Windows Service/Task Scheduler. Khởi động ứng dụng không tự xử lý PDF.

### Kiểm thử trên PDF thật

```bash
VNFINANCE_TEST_PDF=/duong-dan/FPT_BCTC_Q3_2025.pdf dotnet test tests/VnFinanceExtractor.Tests -c Release
```

Giữ nguyên nội dung PDF gốc. Không tạo số liệu giả cho tệp lỗi hoặc bản scan không đọc đủ. Người dùng tự chọn nguồn tải tài liệu; ứng dụng không tự tải PDF từ HOSE/HNX, CafeF hay Vietstock trong luồng cập nhật bảng.

## File tổng hợp toàn danh mục

Nút **Xuất tổng hợp** ghi `data/extracted/BCTC_TongHop_ToanDanhMuc.xlsx`. Luồng cập nhật bảng làm mới file sau khi nhận dữ liệu; số hóa thủ công cũng đồng bộ kết quả. Nếu Excel đang khóa file, lượt cập nhật sau thử lại. CLI `market <năm>` xuất bản theo năm và dùng năm trước làm ngữ cảnh tính chỉ số bình quân/tăng trưởng.

Workbook gồm 5 sheet:

- `Tong hop Quy`: một dòng kỳ quý mới nhất có dữ liệu cho mỗi mã.
- `Tong hop Nam`: một dòng năm mới nhất có dữ liệu cho mỗi mã.
- `Lich su BCTC`: toàn bộ mã/năm/quý, không trộn báo cáo quý và báo cáo năm.
- `Cong thuc va huong dan`: định nghĩa, công thức và điều kiện dùng chỉ số.
- `Nguon tung o`: nguồn, thời điểm và cơ sở số liệu cho từng ô được bổ sung; không gộp nguồn dài vào một ô Excel.

Ba bảng dữ liệu có **103 cột**, gồm STT, thông tin doanh nghiệp/kỳ, đơn vị từng BCTC, các chỉ tiêu CĐKT/KQKD/LCTT, 30 cột chỉ số và phần kiểm định/nguồn. Số liệu là ô số Excel, có định dạng tiền/tỷ lệ, bộ lọc, nhóm tiêu đề và cố định 5 cột đầu cùng 2 hàng tiêu đề. Số tiền giữ đơn vị gốc được ghi riêng cho từng báo cáo; các chỉ số liên báo cáo chỉ tính khi đơn vị và phạm vi đã được xác minh.

28 chỉ số có thể tính từ đầu vào phù hợp: thanh toán hiện hành/nhanh/tiền mặt, nợ phải trả và nợ vay trên TS/VCSH, biên lợi nhuận, LNST trên số dư cuối kỳ, ROA/ROE và DuPont năm trên số dư bình quân, khả năng trả lãi vay, chất lượng dòng tiền và tăng trưởng doanh thu/LNST năm. Không thường niên hóa một quý; chỉ số bình quân và tăng trưởng cần năm trước cùng phạm vi. P/E và P/B giữ trống khi thiếu dữ liệu định giá phù hợp. FCF năm dùng CFO trừ trị tuyệt đối chi mua/xây dựng TSCĐ, TSDH thực tế (mã 21) đã xác minh; không dùng toàn bộ CFI làm CapEx.

Mỗi chỉ tiêu mới lưu bằng chứng đã bóc tách vào SQLite. Không đọc được trường nào thì để trống trường đó, không thay bằng số 0. Dữ liệu cũ cần số hóa lại PDF một lần để bổ sung bằng chứng này; checkpoint đã được đánh phiên bản để hỗ trợ việc đọc lại. Các kiểm thử trên số liệu thật vẫn yêu cầu `VNFINANCE_TEST_PDF`, không tạo số liệu/PDF thay thế.

## Giao diện không gian nghiên cứu

Bản Desktop bám bố cục ảnh tham chiếu: điều hướng xám đậm, vùng dữ liệu sáng, tab ngang theo chức năng và nút thao tác xanh lá. Tổng quan có ba dải chỉ tiêu cam/xanh dương/xanh lá; các trang bảng dữ liệu ẩn dải này để dành diện tích cho bảng. Thanh công cụ cập nhật phạm vi 8 quý / 5 năm và tải theo mã; tải full đã ẩn và vô hiệu hóa. Ô tìm mã hỗ trợ **Ctrl+K**. Tổng quan hiển thị doanh thu, LNST, tỷ suất trên VCSH và tổng tài sản từ các trường đã xác minh; đơn vị được rút gọn theo triệu/tỷ VNĐ khi biết hệ số quy đổi. Bảng báo cáo có cột chỉ tiêu cố định, số căn phải và dòng tổng phân cấp. Các màn hình chưa có dữ liệu hiển thị hướng dẫn thay vì số liệu mẫu.

Bảng chỉ số dùng cùng `ComputeSummary` với file Excel tổng hợp. Nguồn/phạm vi/đơn vị chưa đủ thì giữ trống; không hiển thị Altman Z như một kết luận mặc định. Đã biên dịch chéo trên Linux và chạy kiểm tra khởi tạo WPF/SQLite trên Windows Server 2022; chưa kiểm tra tương tác bàn phím/chuột trực tiếp trên Windows 11.

### Tab chức năng và vùng dữ liệu chính

Menu trái chọn nhóm; tab ngang đổi theo nhóm đang mở, không lặp lại menu trái:

- Tổng quan: Tổng quan / Báo cáo đã lưu / Báo cáo chậm.
- BCTC: Cân đối kế toán / Kết quả kinh doanh / Lưu chuyển tiền tệ.
- Chỉ số: Lọc tăng trưởng / Phân tích tự động / Tất cả / Sinh lời / Thanh khoản / Cơ cấu vốn / Dòng tiền / DuPont và tăng trưởng.
- PDF: Số hóa một PDF / Quét thư mục tải về.
- Dữ liệu: Xuất theo mã / Tổng hợp danh mục / Nhật ký cập nhật.

Vùng trung tâm sử dụng hàng/cột giãn theo cửa sổ và chiếm phần lớn diện tích. Các tab danh sách có lọc quý/năm, tìm kiếm, đếm bản ghi thật và phân trang 20/50/100 dòng. Nút Xem báo cáo mở đúng kỳ đã chọn. Khi quay lại nhóm chức năng, lựa chọn tab trước đó được giữ trong phiên ứng dụng. Không thêm các mô-đun thu/chi, bán hàng hoặc kế toán kho chưa có nghiệp vụ chỉ để mô phỏng ảnh tham chiếu.


### Lọc tăng trưởng và phân tích BCTC tự động

Trong nhóm **Chỉ số**, tab **Lọc tăng trưởng** quét danh sách mã đang theo dõi trên dữ liệu SQLite đã số hóa. Mặc định chọn năm hoàn tất gần nhất và phân loại tăng trưởng khi doanh thu, LNST đều tăng nghiêm ngặt (> 0) so với năm trước có nền dương. Đây là mô tả tăng trưởng năm, không phải chứng nhận tăng trưởng bền vững. CFO/LNST được đối chiếu riêng: CFO âm, chưa bù đắp hoặc bù đắp LNST; không dùng một tỷ số để kết luận chất lượng lợi nhuận. Không cài sẵn ngưỡng 10%, 15% tùy ý. Có thể bật **Thêm ngưỡng cá nhân**, yêu cầu thêm CFO dương hoặc ROE tối thiểu (trên VCSH bình quân), rồi nhấn **Lọc & phân tích**; các ngưỡng này được ghi rõ là lựa chọn sàng lọc, không phải chuẩn ngành. Chọn **Tất cả trạng thái** để xem cả mã thiếu dữ liệu, chưa đạt và cần mẫu chuyên ngành. Bảng kết quả chiếm vùng trung tâm; nút **Phân tích** mở nhận xét của đúng mã và năm.

Chỉ so sánh hai BCTC **năm** cùng mã/phạm vi, có nguồn PDF, bằng chứng trường và đơn vị đã xác minh. Nền doanh thu/LNST không dương không được diễn đạt thành phần trăm tăng trưởng; chuyển từ lỗ sang lãi được ghi riêng là phục hồi. Chưa lọc tăng trưởng quý khi chưa xác minh được quý đơn lẻ hay lũy kế. Ngân hàng, chứng khoán, bảo hiểm được đánh dấu cần mẫu chuyên ngành. Thiếu dữ liệu giữ trống và ghi lý do, không được coi là đạt tiêu chí.

Tab **Phân tích tự động** trình bày tăng trưởng, biên lợi nhuận, ROA/ROE, thanh khoản, cơ cấu nợ, CFO/LNST và các điểm cần đối chiếu khi đủ đầu vào. Nhận xét dùng công thức trên dữ liệu thật đã lưu, có nguồn PDF và thời điểm cập nhật; không tạo dự báo hay khuyến nghị mua bán. Sau số hóa/tải dữ liệu, kết quả đang mở được làm mới. **Xuất kết quả Excel** ghi đúng trạng thái đang hiển thị vào ba sheet kết quả, nhận xét và tiêu chí; cột tỷ lệ của file bộ lọc dùng điểm phần trăm (10 nghĩa là 10%).

Kiểm thử đối chiếu tăng trưởng cần hai PDF BCTC năm thật của cùng mã, hai năm liên tiếp:

```bash
VNFINANCE_TEST_PDF=/duong-dan/BCTC_Nam_HienTai.pdf VNFINANCE_TEST_PRIOR_PDF=/duong-dan/BCTC_Nam_Truoc.pdf dotnet test tests/VnFinanceExtractor.Tests -c Release
```

Nếu chưa cung cấp PDF thật, các kiểm thử phụ thuộc PDF được bỏ qua; các kiểm thử chặn dữ liệu thiếu và xuất workbook rỗng vẫn chạy, không sinh số tài chính mẫu.

Phân tích tự động ghi rõ chưa thể kết luận tăng trưởng bền vững nếu chưa xác minh lợi nhuận bất thường, hồi tố, ý kiến kiểm toán, xu hướng nhiều năm và bối cảnh ngành. Không có một mức tăng trưởng hay ROE chuẩn chung cho mọi doanh nghiệp.


### Windows: EXE không mở

Bản `VnFinance-Windows-Portable.zip` phát hành kèm .NET 8 Desktop Runtime x64, không yêu cầu cài .NET riêng. Giải nén **toàn bộ** ZIP vào thư mục có quyền ghi (ví dụ trong Documents), chạy `Chay_VnFinance.bat`; không chỉ chép riêng EXE. Không dùng bản này trên Windows ARM/x86. Bản Growth cũ dung lượng nhỏ vẫn cần cài .NET 8 Desktop Runtime x64.

Lỗi khi khởi tạo cửa sổ/SQLite/thư mục được hiển thị và lưu ở `%LOCALAPPDATA%\VnFinanceExtractor\logs\startup-*.log` (thư mục tạm là dự phòng). Nếu lỗi xảy ra trước khi .NET vào chương trình, chạy `ChanDoan_KhoiDong.bat` để lấy `host.log` tại cùng thư mục logs. Các log chẩn đoán giúp xác định nguyên nhân; bản build trên Linux chưa thay thế được kiểm thử khởi chạy thực tế trên Windows.

Lệnh đóng gói có runtime:

```bash
dotnet publish src/VnFinanceExtractor.Desktop/VnFinanceExtractor.Desktop.csproj -c Release -r win-x64 --self-contained true -p:EnableWindowsTargeting=true -p:PublishSingleFile=false -p:PublishTrimmed=false -o artifacts/windows-portable
```

File cấu hình và danh sách mã được tự chép khi build/publish. Giữ toàn bộ DLL/native runtime cùng thư mục EXE.

Các kiểm thử workbook trên SQLite thật chỉ chạy khi đặt `VNFINANCE_TEST_DATA_DIR` tới thư mục dữ liệu kiểm thử riêng có `extracted/vnfinance_data.db`. Khi chưa cung cấp, ghi rõ bỏ qua thay vì lấy database mặc định rỗng và báo kết quả sai; không dùng dữ liệu mẫu.


## Bản tối ưu cho kho PDF lớn và nhập tay

- Ưu tiên bảng CafeF/VNDIRECT, PDF chỉ bù khi thiếu. Tải theo luồng stream có checkpoint; không nạp kho PDF vào RAM. Số hóa PDF chạy thủ công trên tab riêng, độc lập với cập nhật nguồn. Một file lỗi không chặn các kỳ khác.
- Số hóa tự cấu hình 1–8 tệp và OCR 1–6 tác vụ theo CPU, có ngân sách dùng chung. Lưu checkpoint sau mỗi 50 tệp và lúc kết thúc/dừng; cùng một file/kỳ có khóa để tránh xử lý trùng và ghi đè chéo. Checkpoint gắn danh tính SQLite: thay database phải đọc lại dữ liệu, không bỏ qua chỉ vì manifest cũ.
- Đọc PDF một lần cho thao tác số hóa đơn lẻ. Quét danh sách, đọc tổng hợp, xuất workbook chạy nền; giới hạn độ dài nhật ký. Nút **Dừng** hủy giữa các trang PDF/OCR và giữ tiến độ đã hoàn tất.
- Đã bỏ số điền cứng, số năm trước ước lượng và chi tiết dòng tiền suy bằng hệ số. Bảng liên kỳ ghép bằng mã/tên chỉ tiêu, không ghép theo vị trí dòng. BCTC giữ các cột số theo PDF; chưa xác minh tiêu đề thì không tự gọi cột đó là quý/lũy kế/đầu năm.
- Số tiền được giữ đúng đơn vị gốc; chỉ KPI ghi tỷ VNĐ mới quy đổi theo hệ số đã xác minh. SQLite lưu bản decimal chính xác trong bằng chứng JSON; workbook giữ số trên 15 chữ số dạng văn bản để Excel không làm tròn. Số 0 thật khác ô thiếu dữ liệu.
- Mỗi kỳ có bản Excel, JSON trích xuất và trạng thái độ đầy đủ. Giữ toàn bộ dòng/cột nguồn của ba bảng, thuyết minh và ý kiến kiểm toán; mô hình chỉ tiêu chuẩn hóa vẫn có phạm vi riêng và không thay toàn bộ nguồn gốc. Ngân hàng/chứng khoán/bảo hiểm được giữ dòng nguồn, không áp mã số doanh nghiệp chung để tự lấp số chuyên ngành.

### Nhập tay và Desktop

Trong **Tiện ích → Bổ sung BCTC bằng tay…**, chọn mã/kỳ, phạm vi và cơ sở quý đơn lẻ/lũy kế; nhập những ô trống hoặc sửa ô từng nhập tay. Chọn đơn vị ở từng dòng, kiểm tra cột xem trước, ghi nguồn đối chiếu và xác nhận rồi nhấn **Lưu & đồng bộ file**. Không sửa số PDF đã xác minh qua bảng này. Các giá trị nhập, nguồn, thời gian và lịch sử thay đổi được lưu riêng trong SQLite; quét PDF lại không xóa chúng. Nếu PDF mới xung đột thì giữ số PDF và ghi cảnh báo thay vì âm thầm ghi đè.

Sau lưu, phần mềm xuất lại bản theo kỳ, tính lại chỉ số từ đầu vào hợp lệ và cập nhật `data/extracted/BCTC_TongHop_ToanDanhMuc.xlsx`. Một bản đồng bộ nằm ở **Desktop/VnFinance/BCTC_TongHop_ToanDanhMuc.xlsx**. Nếu Excel đang khóa file, dữ liệu nhập vẫn nằm trong SQLite; lượt quét sau thử đồng bộ tiếp. Có thể đặt `Storage.DesktopExportDirectory` trong `storage_settings.json` để đổi thư mục; chuỗi rỗng tắt bản sao Desktop. Đây là đồng bộ từ phần mềm ra Excel, không phải tự nhập lại những sửa đổi trực tiếp trong Excel.

### Xóa PDF sau số hóa

Không tự xóa PDF. Chỉ kỳ được xác nhận đủ chỉ tiêu của mô hình, toàn văn PDF đủ trang không còn cảnh báo chất lượng, đơn vị/phạm vi phù hợp, không còn ô OCR chờ xác minh và không chênh lệch tổng tài sản/nguồn vốn mới được ghi nhận đủ điều kiện lưu trữ. Hồ sơ này cùng Excel/JSON tồn tại độc lập với PDF. Ứng dụng không tự tải lại PDF, kể cả sau khi người dùng xóa tài liệu. Bản nhập tay đầy đủ cũng có hồ sơ tương ứng. Kỳ còn thiếu/OCR chưa xác minh không được coi là hoàn tất. Cần giữ SQLite, các bản Excel/JSON và bản sao lưu; chỉ có file Excel rời từ phiên bản cũ không tự chứng minh toàn bộ số liệu đã kiểm định.

### SSI / VNDIRECT / VCI / KBSV

**Tiện ích → Đối chiếu SSI / VCI / VNDIRECT…** lấy phản hồi thật và ghi workbook tham chiếu cùng JSON gốc trong `data/extracted/sources/<MÃ>/`. Phản hồi được lưu tạm 6 giờ để tránh gọi lặp. Đã đọc được SSI finance-indicator; dữ liệu này chưa có đủ thông tin đơn vị, phạm vi, cơ sở kỳ để tự bù an toàn vào BCTC. VNDIRECT/VCI có thể bị 403/503 trong môi trường hiện tại; KBS/KBSV chưa có endpoint BCTC/ánh xạ được xác minh nên chưa kích hoạt tự lấy. Không tuyên bố đã tích hợp bù tự động cả bốn nguồn. Có thể dùng thông tin đã đối chiếu để nhập tay; lớp ghép dữ liệu chỉ nhận cùng mã/kỳ/đơn vị/phạm vi, giữ nguồn từng ô và không ghi đè số gốc khi có xung đột.

### Kiểm thử và giới hạn kiểm chứng

Các kiểm thử thiếu dữ liệu/ánh xạ/chống số giả chạy độc lập. `VNFINANCE_TEST_SCANNED_PDF` nhận PDF scan thật. `VNFINANCE_TEST_OCR_CAPTURE` nhận JSON OCR thật có `SourcePdf`, `Sha256`, `Pages` để kiểm tra luồng OCR → xác minh từng ô → SQLite → Excel/Desktop → giữ số sau khi xóa bản sao PDF. Không tạo PDF hoặc số liệu tài chính mẫu. `VNFINANCE_TEST_LIVE_SOURCES=1` bật kiểm thử website thật, tách khỏi kiểm thử ổn định để lỗi mạng không bị hiểu thành kiểm định số liệu thành công.

Đã kiểm tra luồng dữ liệu với PDF FPT 2024 thật và bản OCR từ các trang nguồn, đối chiếu SHA-256. Đã khởi tạo thành công EXE/WPF/SQLite trên Windows Server 2022 trong GitHub Actions; chưa kiểm thử trực tiếp OCR tích hợp/ngôn ngữ và tương tác trên Windows 11. Chưa đo hiệu năng trên kho 20 GB ở máy người dùng, không cam kết hệ số tăng tốc hoặc độ chính xác tuyệt đối trên toàn bộ kho chưa được cung cấp.

Độ đầy đủ 50 trường kỳ hiện tại không xác nhận toàn bộ thuyết minh hoặc các cột so sánh OCR. Nếu cần giữ khả năng đối chiếu nguyên bản các phần đó, cần lưu PDF/bản sao gốc; các cột OCR còn lại vẫn ghi rõ chưa xác minh.


Khởi động không tự quét lại toàn bộ kho PDF cũ 20 GB. Với PDF đã tải trước đó, vào **Số hóa PDF → Quét thư mục PDF đã tải** một lần. Không có bộ giám sát tự chạy OCR. PDF người dùng tự tải sẽ chờ thao tác số hóa thủ công. Cập nhật tự động chỉ kiểm tra mã còn thiếu; mã đã có kỳ hiện hành chờ cửa sổ công bố quý/năm tiếp theo.

Workflow **Windows build and startup check** chạy thủ công (`workflow_dispatch`), biên dịch bản kèm runtime, kiểm thử dữ liệu và khởi tạo EXE/WPF trên Windows Server 2022 bằng `--smoke-test`. Chế độ này dùng thư mục kiểm thử riêng, bỏ tự quét/tải mạng và không sinh số liệu tài chính; marker chỉ ghi ứng dụng đã khởi tạo. Kiểm tra này không thay thế kiểm thử OCR/ngôn ngữ và tương tác trực tiếp trên Windows 11.

JSON trích xuất lưu SHA-256 của PDF gốc (tính một lần khi số hóa, không băm lại cả kho ở mỗi lượt giám sát). Hồ sơ lưu trữ gắn phiên bản của dữ liệu/PDF/nhập tay hiện tại; thay nguồn hoặc sửa số liệu làm mất hiệu lực xác nhận cũ cho đến khi xuất/kiểm định lại. Đường dẫn bản xuất được lưu tương đối với database để hỗ trợ di chuyển nguyên thư mục dữ liệu.

Kiểm chứng Windows: [workflow chạy thành công tại commit 77ebd9c](https://github.com/tunv18/VnFinanceExtractor/actions/runs/40125337798), có artifact `VnFinance-Windows-x64-Portable`. Bản này đã chạy kiểm tra khởi động thật trên Windows Server 2022; không đồng nghĩa đã kiểm tra đầy đủ dữ liệu/OCR của máy người dùng.

Khi nâng cấp từ bộ đọc cũ, các trường chưa có `ExtractionVersion` hiện tại được đánh dấu chưa xác minh, kể cả trường cũ từng được tự suy tổng. Chúng không xuất thành số đã xác minh trong file tổng hợp/chỉ số cho đến khi quét PDF lại hoặc được xác nhận nhập tay. Đây là bước đọc lại một lần, không phải yêu cầu tải lại PDF đang có. Khi cập nhật chương trình, giữ nguyên thư mục `data`, SQLite, cấu hình và danh sách mã riêng.


### Trợ lý tài chính và nguồn bảng

Xem [hướng dẫn nguồn dữ liệu, ánh xạ BCTC, định giá và trợ lý tài chính](docs/FINANCIAL_ASSISTANT_WORKSPACE.md). Cập nhật chỉ lấy dữ liệu bảng; PDF do người dùng tự tải và xử lý riêng khi cần. Trợ lý dùng Kilo/API cloud, nhập khóa trên giao diện và lưu bảo vệ bằng Windows DPAPI; không chạy mô hình AI local. Trợ lý chỉ mở biểu mẫu chỉnh dữ liệu tài chính có kiểm tra, không sửa code/PDF gốc; số liệu chưa xác minh không tự dùng tính chỉ số.

Trong **Trợ lý AI → Model & API**, model nhập tay vẫn có thể dùng qua **Kilo Gateway** với khóa Kilo: bấm **Nhập model khác trong Kilo**, gõ Model ID và **Kiểm tra API / model**. Có thêm cấu hình API tương thích OpenAI của nhà cung cấp khác; không bắt buộc lấy danh sách model.

Đánh giá/định giá bổ sung: **CASA, CoR, NIM năm/TTM, ROIC, DSO/DIO/DPO/CCC**, beta OLS từ CSV giá thật, CAPM/Ke/WACC, cầu nối FCFF, dự báo từng năm và thu nhập thặng dư. Xem [nguồn đầu vào, công thức và giới hạn](docs/VALUATION_AND_RISK.md). Không tự điền beta/lãi suất hay coi đầu vào chưa xác minh là dữ liệu thật.

Ghép toàn bộ lịch sử dữ liệu bảng CafeF: [quy tắc dòng/cột, dữ liệu đã tải và kiểm thử nguồn thật](docs/CAFEF_TABLE_MAPPING.md).


Liên kết hai dự án bằng [Excel tổng hợp có schema phiên bản](docs/VNSTOCK_EXCEL_LINK.md). [Icon và tạo shortcut Desktop Windows](docs/WINDOWS_SHORTCUT.md).


**Trợ lý robot nổi:** xuất hiện ngoài các tab, kéo để đặt vị trí, bấm để mở chat riêng. Có bong bóng hội thoại, gợi ý hỏi, thu gọn vào robot, phiên mới theo mã/kỳ hiện tại và ngăn Model/API. [Chi tiết và phạm vi kiểm tra](docs/CAFEF_PIPELINE_AUDIT.md).


Cửa sổ chat dùng toàn bộ chiều rộng; bánh răng mở [cài đặt kiểu VS Code/Kilo, tra cứu và lịch sử](docs/ASSISTANT_SETTINGS_AND_HISTORY.md). Hỗ trợ API/model trả phí, đọc dữ liệu các mã khác, tìm nguồn web qua công cụ và tự lưu/khôi phục hội thoại trong thư mục dữ liệu. Không cần chạy AI local.
