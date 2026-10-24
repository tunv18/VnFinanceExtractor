# VnFinance Terminal (Local Desktop Application)

> **Phần mềm chạy 100% trên máy tính (Windows Desktop/WPF) — Tải, số hóa và phân tích BCTC chuẩn Thông tư 200/2014/TT-BTC.**
> Chỉ tải các mã có trong `symbols_whatlists.txt`, dữ liệu lưu theo từng mã trong thư mục `data/`.

---

## 1. Hai nút cập nhật và ô tìm mã

| Nút | Nội dung tải | Khi nào dùng |
|---|---|---|
| **⬇ TẢI BCTC 8 QUÝ** *(khuyên dùng)* | BCTC Quý: 8 quý gần nhất đã kết thúc kỳ | Phân tích ngắn hạn, theo dõi xu hướng 2 năm gần nhất |
| **⬇ TẢI BCTC 5 NĂM** | Báo cáo năm (đã kiểm toán) của 5 năm gần nhất | Phân tích dài hạn, định giá, DuPont 5 năm |
| **⬇ TẢI TOÀN BỘ LỊCH SỬ** | Quét từ năm 2009 tới nay: 4 quý + cả năm cho mỗi năm | Làm dữ liệu nền cho `vn stock data`, backtest |

Hai nút cập nhật chỉ tải trong phạm vi 8 quý / 5 năm. **Tải full lịch sử…** là thao tác riêng, chỉ chạy khi người dùng bấm và xác nhận; từ năm 2009 đến nay. Ô tìm mã hỗ trợ gõ mã và Enter để xem dữ liệu, không tự tải lịch sử.

Các thao tác tải:
* Chỉ xử lý các mã trong **`symbols_whatlists.txt`** (mỗi dòng một mã). File trống ⇒ **không tải gì cả** (hiện hướng dẫn thay vì tự dùng danh sách khác).
* Chạy **đa luồng**, kỳ nào đã có trong SQLite thì **bỏ qua** (incremental).
* **Tự động số hóa mọi tệp PDF** đang nằm trong `data/downloads/` trước khi tải dữ liệu mới.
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
* **Nộp chậm / nộp bù**: tiếp tục kiểm tra trong phạm vi mặc định cho đến khi có PDF đã số hóa. Lỗi nguồn được báo riêng và thử lại sau 1 giờ; lỗi kết nối không đồng nghĩa doanh nghiệp chưa công bố.
* Bảng **“MÃ NỘP CHẬM / NỘP BÙ BCTC”** trên Tổng quan liệt kê từng mã chưa có BCTC kỳ đã tới hạn, số ngày trễ và hạn nộp.

## 3. Số hóa PDF tự động

* Khi ứng dụng đang mở, thư mục tải về được kiểm tra mỗi 30 giây, độc lập với mùa công bố. CLI `watch` cũng chạy liên tục cho tới Ctrl+C.
* PDF mới tải về `data/download/bctc_nam/<MÃ>` và `data/download/bctc_quy/<MÃ>` được bóc tách, chuẩn hóa vị trí chỉ tiêu, kiểm định cân đối, tính chỉ số và ghi vào SQLite (`data/extracted/vnfinance_data.db`).
* Mã và kỳ được xác định từ tên tệp (`<MÃ>_Q<n>_<Năm>.pdf`), ưu tiên hơn metadata trong file — tránh nhận nhầm kỳ.
* PDF **bản scan không có text layer**: báo rõ “cần OCR”, **không** sinh số liệu thay thế.
* Tải vào tệp `.part`, kiểm tra dấu PDF và phần kết thúc rồi mới đổi tên. Chỉ ghi checkpoint sau số hóa/xuất Excel thành công; PDF mới/thay đổi được kiểm tra SHA-256, phân biệt cả đường dẫn khi trùng tên.
* Tab **Số hóa PDF** cho phép chạy lại thủ công cho một tệp hoặc toàn bộ thư mục.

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
└── pdf_scan_state.json Mốc quét theo mã/kỳ còn thiếu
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
dotnet run --project src/VnFinanceExtractor.Cli -- watch     # theo dõi PDF và tự quét liên tục
dotnet run --project src/VnFinanceExtractor.Cli -- late      # mã nộp chậm / nộp bù
dotnet run --project src/VnFinanceExtractor.Cli -- digitalize # số hóa PDF đã tải
```

## Nguồn PDF và giới hạn xác minh

Hai nút cập nhật, `8q`, `5y`, `full`, `season` và `watch` dùng luồng PDF công khai. Đã xóa bộ sinh số liệu và PDF mẫu; không tự điền số liệu, tên hãng kiểm toán hoặc ý kiến chấp nhận toàn phần khi thiếu bằng chứng. CafeF được tìm qua danh sách tin doanh nghiệp có phân trang và PDF đính kèm trong bài công bố; trang tài liệu công khai Vietstock là nguồn bổ sung cho các liên kết PDF hiển thị trực tiếp. Trang yêu cầu đăng nhập/JavaScript hoặc API riêng chưa được hỗ trợ tự động. Chỉ nhận kỳ được ghi rõ trong tiêu đề tài liệu; bỏ tin ký hợp đồng kiểm toán, không suy kỳ từ ngày đăng tin. Mỗi mã có giới hạn 100 trang CafeF; chạm giới hạn được báo là lịch sử chưa được xác minh đầy đủ.

Các phương thức trong `VnStockApiClient` chỉ đọc dữ liệu có dấu nguồn PDF trong SQLite; thiếu dữ liệu thì trả null/danh sách rỗng. Kiểm thử nghiệp vụ PDF dùng tài liệu công bố thật qua biến `VNFINANCE_TEST_PDF`; nếu chưa có file thì báo skipped, không sinh PDF hoặc số liệu thay thế. Kiểm thử lịch và cấu trúc thư mục chạy độc lập. Truy cập nguồn thật còn phụ thuộc khả dụng và cấu trúc trang; khi lỗi, ứng dụng ghi rõ mã bị ảnh hưởng. Không coi một lượt không tìm được liên kết là bằng chứng không tồn tại báo cáo.

Cần giữ ứng dụng hoặc tiến trình CLI `watch` đang chạy để tự động hoạt động; hiện chưa cài Windows Service/Task Scheduler. Khi tắt ứng dụng, các tệp đã tải vẫn được xử lý vào lần mở kế tiếp.

### Kiểm thử trên PDF thật

```bash
VNFINANCE_TEST_PDF=/duong-dan/FPT_BCTC_Q3_2025.pdf dotnet test tests/VnFinanceExtractor.Tests -c Release
```

Giữ nguyên nội dung PDF gốc. Các tệp tải dở hoặc bản scan không được tạo số liệu giả để lấp chỗ trống. Chưa xác minh được đường tải tự động HOSE/HNX trong môi trường hiện tại (HTTP 503); không khai báo đã tích hợp nguồn sở trước khi kiểm tra được danh sách công bố và tệp thật. CafeF/Vietstock cũng có thể lỗi theo thời điểm. Nên ưu tiên nguồn sở khi kết nối được, rồi mới dùng nguồn tổng hợp dự phòng.

## File tổng hợp toàn danh mục

Nút **Xuất tổng hợp** ghi `data/extracted/BCTC_TongHop_ToanDanhMuc.xlsx`. Luồng tải/số hóa tự động làm mới file một lần sau mỗi lượt có PDF mới; nếu Excel đang khóa file, lượt quét sau thử lại. CLI `market <năm>` xuất bản theo năm và dùng năm trước làm ngữ cảnh tính chỉ số bình quân/tăng trưởng.

Workbook gồm 4 sheet:

- `Tong hop Quy`: một dòng kỳ quý mới nhất có dữ liệu cho mỗi mã.
- `Tong hop Nam`: một dòng năm mới nhất có dữ liệu cho mỗi mã.
- `Lich su BCTC`: toàn bộ mã/năm/quý, không trộn báo cáo quý và báo cáo năm.
- `Cong thuc va huong dan`: định nghĩa, công thức và điều kiện dùng chỉ số.

Ba bảng dữ liệu có **101 cột**, gồm STT, thông tin doanh nghiệp/kỳ, đơn vị từng BCTC, các chỉ tiêu CĐKT/KQKD/LCTT, 30 cột chỉ số và phần kiểm định/nguồn. Số liệu là ô số Excel, có định dạng tiền/tỷ lệ, bộ lọc, nhóm tiêu đề và cố định 5 cột đầu cùng 2 hàng tiêu đề. Số tiền giữ đơn vị gốc được ghi riêng cho từng báo cáo; các chỉ số liên báo cáo chỉ tính khi đơn vị và phạm vi đã được xác minh.

27 chỉ số có thể tính từ đầu vào phù hợp: thanh toán hiện hành/nhanh/tiền mặt, nợ phải trả và nợ vay trên TS/VCSH, biên lợi nhuận, LNST trên số dư cuối kỳ, ROA/ROE và DuPont năm trên số dư bình quân, khả năng trả lãi vay, chất lượng dòng tiền và tăng trưởng doanh thu/LNST năm. Không thường niên hóa một quý; chỉ số bình quân và tăng trưởng cần năm trước cùng phạm vi. P/E, P/B và FCF giữ trống cho đến khi có giá/số cổ phiếu/CapEx phù hợp, không dùng toàn bộ CFI làm CapEx.

Mỗi chỉ tiêu mới lưu bằng chứng đã bóc tách vào SQLite. Không đọc được trường nào thì để trống trường đó, không thay bằng số 0. Dữ liệu cũ cần số hóa lại PDF một lần để bổ sung bằng chứng này; checkpoint đã được đánh phiên bản để hỗ trợ việc đọc lại. Các kiểm thử trên số liệu thật vẫn yêu cầu `VNFINANCE_TEST_PDF`, không tạo số liệu/PDF thay thế.

## Giao diện không gian nghiên cứu

Bản Desktop bám bố cục ảnh tham chiếu: điều hướng xám đậm, vùng dữ liệu sáng, tab ngang theo chức năng và nút thao tác xanh lá. Tổng quan có ba dải chỉ tiêu cam/xanh dương/xanh lá; các trang bảng dữ liệu ẩn dải này để dành diện tích cho bảng. Thanh công cụ giữ hai thao tác cập nhật 8 quý / 5 năm; tải full nằm trong **Tùy chọn** và cần xác nhận. Ô tìm mã hỗ trợ **Ctrl+K**. Tổng quan hiển thị doanh thu, LNST, tỷ suất trên VCSH và tổng tài sản từ các trường đã xác minh; đơn vị được rút gọn theo triệu/tỷ VNĐ khi biết hệ số quy đổi. Bảng báo cáo có cột chỉ tiêu cố định, số căn phải và dòng tổng phân cấp. Các màn hình chưa có dữ liệu hiển thị hướng dẫn thay vì số liệu mẫu.

Bảng chỉ số dùng cùng `ComputeSummary` với file Excel tổng hợp. Nguồn/phạm vi/đơn vị chưa đủ thì giữ trống; không hiển thị Altman Z như một kết luận mặc định. Đã biên dịch chéo WPF trên Linux; cần Windows để kiểm tra hiển thị thực tế và tương tác bàn phím/chuột.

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
