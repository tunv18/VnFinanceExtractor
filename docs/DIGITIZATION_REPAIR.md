# Số hóa bảng gốc và sửa thiếu dữ liệu

## Phạm vi cuối cùng theo yêu cầu

- CĐKT / báo cáo tình hình tài chính, KQKD, LCTT: giữ nguyên dòng, tiêu đề và tất cả cột số.
- Ý kiến kiểm toán và vấn đề nhấn mạnh; kết luận soát xét được ghi riêng, không coi là ý kiến kiểm toán.
- Bỏ thuyết minh khỏi đầu ra số hóa. OCR có thể đọc một trang ranh giới để xác định đã sang thuyết minh.
- Không build, chạy test .NET hoặc tạo EXE trong lượt sửa này.

## Nguyên nhân đã xác định

Ghép dòng PDF/OCR bằng bucket tọa độ cố định có thể tách tên/mã khỏi số. Bộ đọc chỉ nhận ít tiêu đề trong 12 dòng đầu; PDF hỗn hợp/scan có lớp chữ lỗi có thể bỏ sót IS/CF. Danh sách kỳ chỉ lấy CĐKT; query tổng hợp cũng bỏ IS/CF có source_file khác. OCR chưa xác minh bị loại khỏi tổng hợp/chỉ số — không sửa bằng cách xác minh hàng loạt. OCR cũ đọc cả thuyết minh, không có checkpoint trang. Nút nguồn thoát im lặng khi chương trình bận. Bảng tổng hợp không tự làm mới theo tiến độ và chỉ cho tới 100 dòng/trang.

PDF AAA thực tế: `AAA_BCTC_Q1_2026_HopNhat.pdf`, 7.070.420 byte, 39 trang. pdftotext cho thấy text layer sai nhiều. Trang vật lý 6–7 là KQKD nằm ngang 90° trong trang A4 dọc. Đã render/xem trang 6, xoay về hướng đọc và OCR thử trang 3–10 bằng Tesseract tiếng Việt để kiểm tra nguồn thật; không đóng gói Tesseract. Có bốn cột số: quý hiện tại, cùng kỳ, lũy kế hiện tại, lũy kế cùng kỳ.

Mẫu AAA thay mã: 280 tổng tài sản, 270 tài sản dài hạn khác; 160/250/260/321/339/420 khác mẫu cũ. IS dùng 22 doanh thu tài chính, 23 chi phí tài chính, 24 lãi vay. Nhận dạng theo dòng nguồn, không dựa vào mỗi năm 2026. FieldCodes giữ mã từng mẫu để bổ sung tay không ghi nhầm dòng.

## Pipeline mới

1. Khi có mã từ tên PDF, bắt đầu lấy nguồn SSI/VCI/VNDIRECT song song với đọc/OCR PDF. Một task nguồn được dùng chung cho các kỳ cùng mã trong phiên; tối đa hai mã lấy nguồn cùng lúc.
2. Ghép dòng theo chiều cao chữ. Với hướng ban đầu không nhận được cấu trúc, thử 90/270/180°, chọn hướng có score tiêu đề/dòng bảng tốt hơn. PDF gốc không bị chỉnh sửa.
3. Lưu checkpoint chữ/tọa độ từng trang trong `data/extracted/.ocr-cache`. Khóa gồm đường dẫn, dung lượng, mtime, ngôn ngữ và phiên bản capture. Lượt tiếp theo dùng trang đã lưu; remap từ tọa độ mà không nhận dạng ảnh lại. Snapshot `.trichxuat.json` giữ SourcePages gồm bảng chính và báo cáo kiểm toán/soát xét.
4. Sau khi thấy cả ba loại bảng, dừng ở ranh giới thuyết minh. Không cần ánh xạ đủ 50 trường mới dừng. Không đặt giới hạn số trang khiến mất bảng ở cuối file.
5. Chờ kết quả nguồn trước khi xuất. Chỉ bù ô có ánh xạ, đơn vị, tiền tệ, phạm vi, kỳ và cơ sở quý/lũy kế rõ ràng; giữ provenance và nhập tay trước đó. Xuất workbook/JSON kỳ một lần. Master/Desktop được cập nhật theo batch. Lỗi nguồn được ghi trong snapshot, không buộc OCR lại PDF.

Workbook có sheet `PDF trang NNN`, giữ từng chuỗi chữ/số và cột nguồn kể cả dòng chưa ánh xạ. Đây là bảo toàn đầu ra nhận dạng, không cam kết OCR đúng tuyệt đối hay tái tạo merge/border giống PDF. Các sheet chuẩn/chỉ số vẫn cần dữ liệu xác minh. Sheet không nhận được bảng có trạng thái thiếu bảng, không xuất bảng trắng không giải thích.

Kỳ/query lấy hợp cả ba bảng, giữ nguồn từng bảng. Tính chỉ số ghép bảng vẫn kiểm tra đơn vị/phạm vi. Bảng tổng hợp tự làm mới theo tiến độ tối đa một lượt/20 giây và sau hoàn tất; mặc định Tất cả, vẫn có 20/50/100. Hiện cả mã chưa có dữ liệu, số trường ba bảng, ô chờ xác minh và số kỳ có PDF/lưu trữ trong 8 quý/5 năm. Số kỳ có trên đĩa chưa xác nhận nguồn có bản sửa đổi mới hơn.

Nút đối chiếu thủ công mở cửa sổ ngay, chạy độc lập OCR, hiển thị tiến độ/lỗi; đóng cửa sổ hủy yêu cầu. Dùng nút này để cập nhật lại nguồn khi cần; workbook bổ sung/JSON và master/Desktop được cập nhật từ dữ liệu đã lưu, không OCR lại.

## Giới hạn và kiểm chứng

Phản hồi SSI thực tế hiện có revenue/profit/asset/lengthReport nhưng thiếu đơn vị/phạm vi/cơ sở quý-lũy kế. Adapter không suy đoán những metadata đó. VCI/VNDIRECT phụ thuộc quyền truy cập và schema; adapter chỉ chấp nhận canonical fields cùng metadata tường minh, chưa khẳng định API thực tế cấp đủ schema này. Vì vậy tự gọi song song không đồng nghĩa tự bù được mọi ô. Nguồn lỗi, tham chiếu hay đã bù được ghi rõ. KBSV chưa có endpoint được xác minh.

Bump parser sang evidence-v6 để không bỏ qua dữ liệu sai vĩnh viễn. Giữ các archive v5 đầy đủ. Bản cũ chưa lưu chữ/trang thì phải đọc bổ sung một lần, không thể tái tạo số bị bỏ qua từ XLSX rỗng. Không xóa DB/PDF để làm lại. Không tự xóa PDF; OCR/partial chưa xác minh không đủ điều kiện lưu trữ miễn tải lại.

Đã kiểm tra tĩnh XAML, diff và thực thi SQL tổng hợp trên production schema rỗng; đã xem PDF AAA và OCR thử các trang thật. Đã bổ sung regression tests cho kỳ IS/CF độc lập, ghép dòng, provenance khác file, nguồn thiếu metadata, replay OCR thật và ba bảng AAA/bốn cột. Tests .NET chưa chạy theo yêu cầu không biên dịch. Chưa kiểm chứng tương tác Windows OCR, toàn bộ số liệu AAA bằng Windows, hoặc benchmark bộ 20 GB.

## Sửa từng trang và ghép bản mới nhất

Đã ghép các commit GitHub 89ad2e0 và 53e636d. Giữ các cột chỉ số mới, nhưng dùng bộ tính canonical với đơn vị/phạm vi được xác minh; không lấy giá trị mặc định hoặc coi có một số dương là kỳ đã đủ điều kiện lưu trữ.

Tiện ích `Sửa trang OCR…`: chọn PDF gốc hoặc kỳ đang xem, nhập trang vật lý như `6,7`. File có checkpoint dùng lại các trang khác và chỉ nhận dạng lại trang chỉ định, rồi ghép và xuất lại workbook một lần. Nếu PDF cũ chưa có checkpoint, lần đầu cần đọc bổ sung. Không xóa DB/Excel/PDF để khắc phục.

Ý kiến kiểm toán/soát xét cũng được đọc khi OCR; không còn bỏ qua như luồng OCR cũ. Giữ nguyên trang báo cáo kiểm toán trong sheet nguồn; trích đoạn/kết luận và nhấn mạnh không bị cắt cứng 8/4 dòng. Nội dung OCR được đánh dấu cần đối chiếu. Phân loại kết luận soát xét riêng và sửa nhầm từ UNQUALIFIED thành QUALIFIED.

Kiểm tra cú pháp C# bằng tree-sitter trên toàn bộ src/tests (không biên dịch) đã qua; các kiểm tra XAML/SQL được chạy lại sau merge.

## Kiểm tra nút bấm và lượt rà cuối

- Script `python scripts/check_ui_wiring.py`: 67 event bindings có handler, names không trùng ngoài template, tải full được ẩn/khóa, có lựa chọn Tất cả.
- Tree-sitter: 44 file C# src/tests parse được về cú pháp; không phải kiểm tra type/build/runtime.
- SQL tổng hợp và các bộ lọc year/ticker/pdfOnly chạy trên production schema rỗng. Không sinh số liệu tài chính mẫu.
- Sửa thoát im lặng khi bận/thiếu dữ liệu, bắt lỗi mở thư mục/Excel và nhập tay, dùng pipeline master/Desktop chung cho nút mở tổng hợp.
- Nút Dừng hủy được watcher sweep đang OCR. File lỗi không bị lấy ra khỏi hàng đợi như đã hoàn tất. Mark master dirty trước lưu và giữ revision để không mất lượt cập nhật khi OCR và xuất master cùng chạy hoặc bị hủy.
- Giữ 0 thật khác ô thiếu, bỏ fallback mặc định đơn vị và công thức ROE/ROA ngoài bộ canonical.
- Dọn PDF chỉ xét đúng source receipt đầy đủ, basis stamp hiện tại, workbook/JSON còn tồn tại, và SHA-256 khớp snapshot. Chặn dọn khi tác vụ đang chạy, bỏ tuyên bố an toàn 100% cho file thiếu/OCR chưa xác minh. Giữ 4 quý theo kỳ báo cáo, không theo mtime.
- Chưa chạy ứng dụng/bấm nút thực tế trên Windows, chưa chạy unit tests .NET, chưa benchmark 20 GB. Các giới hạn nguồn SSI/VCI/VNDIRECT nêu trên vẫn áp dụng.

## Tiến độ trực tiếp và tải tiếp khi bị ngắt

- Dòng số đếm xuất hiện ngay dưới cụm nút Cập nhật, cập nhật theo discovery, file nhận xong, OCR từng file và byte đang truyền (tối đa khoảng 4 lần/giây/file).
- Hiện `Đã có X/Y BCTC`, số hóa, lỗi; Y là số đã có/lưu trữ và số PDF thực sự tìm được, ghi rõ khi vẫn đang tìm tổng số. Mục tiêu kỳ 8 quý/5 năm hiển thị riêng. Không báo tải đủ 100% theo tổng ước lượng khi còn kỳ chưa tìm được nguồn.
- Hàng đợi là đường dẫn trên đĩa, không giữ nội dung PDF. Dung lượng hàng đợi theo số kỳ trong kế hoạch, tránh OCR chặn toàn bộ tải mạng sau 8 file như trước. Giữ tối đa 6 mã tải song song, không tạo nhiều kết nối cho từng PDF kiểu IDM.
- `.part` và metadata được giữ khi hủy/mất mạng. Lượt sau bỏ qua PDF hoàn tất, tiếp tục byte còn thiếu với Range + If-Range khi có strong ETag hoặc Last-Modified. Khi server trả 200/đổi file thì truncate riêng file đó, không append sai. Kiểm tra Content-Range, giới hạn chiều dài và header/EOF PDF trước khi đổi tên. Không nối hai mirror CDN có validator khác nhau. Không có validator đáng tin cậy thì không thể tải nối an toàn, phải tải lại riêng file dở.
- Thêm test Range 206 và server bỏ qua Range trả 200 trên bytes PDF thật qua `VNFINANCE_TEST_RESUME_PDF`. Chưa chạy tests .NET theo yêu cầu không biên dịch.

## Tự cấu hình mức song song theo CPU

`ProcessingParallelism.Current` là cấu hình chung được chọn lúc khởi động, dựa trên `Environment.ProcessorCount` (số luồng logic mà tiến trình được phép dùng). Áp dụng cho quét PDF cũ, file tải mới, Windows OCR, tìm/tải PDF, đối chiếu nguồn và mặc định các lệnh CLI. Các tùy chọn CLI chỉ định số luồng tường minh vẫn được giữ.

| Luồng CPU logic | PDF đồng thời | OCR đồng thời | Mã tìm/tải đồng thời | Mã đối chiếu đồng thời |
|---|---:|---:|---:|---:|
| 2 | 1 | 1 | 2 | 1 |
| 4 | 2 | 2 | 4 | 1 |
| 8 | 4 | 4 | 8 | 2 |
| 16 trở lên | 8 | 6 | 12 | 4 |

OCR là một phần trong ngân sách PDF, không cộng hai con số thành số file xử lý đồng thời. Cả PDF cũ và tải mới dùng chung gate của digitalizer. Giữ các khóa ghi SQLite, xuất master và từng kỳ để tránh ghi đè khi tăng mức song song. Có log cấu hình CPU khi mở phần mềm. Đây là chính sách giới hạn theo CPU, không phải tự đo tải CPU/RAM theo thời gian thực hay cam kết tốc độ thực tế. Chưa benchmark trên máy Windows của người dùng; không biên dịch trong lượt thay đổi này.

Thêm `ProcessingParallelismTests` cho máy 1/2/4/8/16/32 luồng và giá trị CPU không hợp lệ. Kiểm tra source/XAML và cú pháp C#; unit tests .NET chưa chạy theo yêu cầu không biên dịch.

## Biểu mẫu, file tổng hợp và phát hiện điểm bất thường

Phân biệt VAS/chế độ và biểu mẫu báo cáo với phạm vi hợp nhất/riêng lẻ: cùng nhóm chuẩn mực không đồng nghĩa dùng chung mã số và chỉ số. `ReportingFamily` lưu riêng cho từng bảng: doanh nghiệp phi tài chính, tổ chức tín dụng (gồm ngân hàng/công ty tài chính tín dụng), chứng khoán, bảo hiểm, hoặc chưa xác định. Nhận dạng theo header pháp nhân/biểu mẫu, không dùng một dòng như “chứng khoán kinh doanh” hay “tiền gửi tại ngân hàng” để đổi ngành. Giữ raw tables cho mọi nhóm; chưa có mapper chuyên ngành đầy đủ thì không gán mã doanh nghiệp sản xuất hoặc chấm thiếu theo 50 trường doanh nghiệp thông thường.

Master có sáu sheet: tổng hợp quý, năm, lịch sử, công thức/hướng dẫn, nguồn từng ô bổ sung và `Doi chieu bat thuong`. Bổ sung mẫu, phạm vi từng bảng, cơ sở kỳ KQKD/LCTT thực tế, số ô chưa xác minh, số phép kiểm tra thực hiện/bị thiếu đầu vào và số điểm cần theo dõi. Không dùng một nhãn phạm vi chung để che CĐKT/KQKD/LCTT khác nhau. Master vẫn chỉ chứa nguồn ưu tiên cho từng mã/kỳ; các bản PDF khác/pháp nhân khác không tự cộng hay trộn vào nguồn đó.

`VerifiedFinancialData` chặn ô OCR chưa xác minh cả ở đầu vào tính chỉ số, phân tích và xuất master, kể cả caller đưa trực tiếp giá trị raw. Không sửa dữ liệu đầu vào. Nhập tay/nguồn bổ sung có provenance và cơ sở kỳ được xác nhận cũng được dùng, không bắt buộc phải có PDF khi tất cả trường liên quan đã xác nhận nguồn.

Phép kiểm tra tự động:
- Tổng tài sản/nguồn vốn; nợ + vốn chủ; tài sản ngắn + dài (phi tài chính).
- Doanh thu thuần = doanh thu bán hàng - giảm trừ; lợi nhuận gộp = doanh thu thuần - giá vốn; LNST = LNTT - thuế hiện hành - thuế hoãn lại (phi tài chính).
- LCTT thuần = CFO + CFI + CFF; tiền cuối kỳ LCTT so với CĐKT sau quy đổi và kiểm tra phạm vi/mẫu.
- Vốn chủ sở hữu âm; LNST năm dương trong khi CFO năm không dương.
- Phải thu/tồn kho tăng nhanh hơn doanh thu, chỉ so sánh năm liền kề cùng cơ sở/phạm vi/đơn vị, có nền dương; không đặt ngưỡng % tùy ý.

Mỗi finding có phép kiểm tra, mức độ, chỉ tiêu, số quan sát, số đối chiếu, chênh lệch và nguồn. Sai lệch được phân biệt với tín hiệu kinh doanh cần theo dõi và thiếu dữ liệu. Biên làm tròn dùng tổng nửa đơn vị chữ số cuối được lưu của từng toán hạng; cross-check quy đổi biên theo đơn vị. Không áp đẳng thức tiền đầu/cuối kỳ khi chưa có ảnh hưởng tỷ giá. Không có cảnh báo không đồng nghĩa đã kiểm tra đủ, không kết luận gian lận hoặc thay thế kiểm toán. Không gán đạt bộ lọc tăng trưởng khi có sai lệch đẳng thức/đối chiếu đã phát hiện.

Completeness và trạng thái audit được siết để không coi có đủ 50 trường nhưng lệch KQKD/LCTT là đã hoàn tất. Parser `pdf-v7` / manifest `evidence-v7` cho phép remap lại từ cache OCR hiện có. Receipt v5/v6 vẫn dùng tránh tải lại bản đã lưu trữ, nhưng nút dọn PDF chỉ xét receipt v7 đã qua các kiểm tra mới.

**Giới hạn:** chưa triển khai đầy đủ mapper và chỉ số riêng NIM/NPL/CAR cho tổ chức tín dụng, tự doanh cho chứng khoán, phí/bồi thường cho bảo hiểm; cần PDF thật tương ứng để đối chiếu trước khi bật. Những nhóm này có raw tables và nhãn chuyên ngành, không tự điền số vào các cột doanh nghiệp sản xuất. Không phân tích chi tiết thuyết minh vì người dùng yêu cầu không số hóa phần đó. Chưa kiểm chứng runtime Windows hoặc chạy unit tests .NET vì yêu cầu không biên dịch vẫn giữ nguyên.

## Bổ sung bộ đánh giá chuyên ngành (phạm vi cuối cùng của lượt này)

Master hiện có **7 sheet**, thêm `Phan tich chuyen nganh`. Mỗi chỉ tiêu có loại hình, nhóm đánh giá, công thức, đơn vị, giá trị, trạng thái, đầu vào còn thiếu, cơ sở đánh giá và nguồn ba bảng. Phần phân tích năm trên giao diện dùng cùng engine.

- Tổ chức tín dụng: nợ xấu/cho vay trước dự phòng, bao phủ nợ xấu, NIM năm trên tài sản sinh lãi bình quân, cho vay/tiền gửi khách hàng, CIR năm, CAR tham chiếu trên vốn đủ điều kiện và tài sản có rủi ro.
- Chứng khoán: dư nợ ký quỹ/VCSH, FVTPL/tổng tài sản, cơ cấu doanh thu môi giới và ký quỹ, vốn khả dụng/tổng giá trị rủi ro.
- Bảo hiểm: tỷ lệ bồi thường phát sinh thuần, chi phí khai thác/quản lý và tỷ lệ kết hợp trên phí thuần được hưởng; biên thanh toán thực có/mức tối thiểu nguồn công bố.
- Phi tài chính (sản xuất/thương mại/dịch vụ): biên gộp/hoạt động/ròng, thanh khoản, nợ vay, khả năng trả lãi, CFO/LNST, FCF, tăng trưởng cùng kỳ. Bất thường phải thu/tồn kho được đối chiếu riêng trong sheet cảnh báo.

Đây là bộ **chỉ tiêu và quy tắc phân tích**, không phải bảng ngưỡng pháp lý đã được xác minh cho mọi tổ chức/kỳ. Không gán mức ROE/NPL/CAR tùy ý để xếp hạng. LDR đơn giản trên số BCTC không tự coi là LDR pháp lý. Không thay vốn đủ điều kiện bằng VCSH, RWA bằng tổng tài sản, dư nợ trước dự phòng bằng số cho vay ròng, phí được hưởng bằng phí gốc, hoặc chi bồi thường bằng bồi thường phát sinh. Chỉ tiêu thiếu được nêu đích danh, không chấm 0 hay kết luận an toàn.

`SectorFinancialCatalog` lưu nhãn nguồn tường minh. Bộ đọc nhận cả dòng mã La Mã/không mã, bảo toàn dòng/cột và ghi bằng chứng riêng; chỉ nhận custom sector facts khi khớp nhãn, loại hình, kỳ, phạm vi và đơn vị. Số OCR vẫn chờ xác minh. Dữ liệu chuyên biệt thường nằm ở thuyết minh/báo cáo tỷ lệ an toàn; do không OCR thuyết minh, không cam kết mọi chỉ tiêu tự có từ ba bảng chính.

Cửa sổ nhập tay có lựa chọn loại hình và danh sách chỉ tiêu tương ứng. Có thể xác nhận/bổ sung sector facts với nguồn rõ ràng; không ép ngân hàng nhập tồn kho/giá vốn. Các bổ sung được lưu SQLite có lịch sử, áp dụng lên báo cáo, JSON, master/Desktop. Adapter nguồn chuẩn hóa nhận cả canonical sector keys nếu có metadata đủ; API SSI/VCI/VNDIRECT thực tế thiếu metadata vẫn chỉ tham chiếu như đã ghi, không tự bù bằng suy đoán.

Kiểm tra cuối: 67 event bindings, cú pháp toàn bộ C# và SQL trên schema rỗng; bổ sung tests nhận dạng loại hình, thiếu dữ liệu không thành kết luận an toàn, loại OCR chưa xác minh, danh mục ngành/nhập tay và header 7 sheet. Tests .NET và chạy thực tế Windows chưa thực hiện vì yêu cầu không biên dịch. Chưa có PDF ngân hàng/chứng khoán/bảo hiểm thật trong lượt này để nghiệm thu toàn bộ ánh xạ; cần đối chiếu các mẫu thật trước khi coi các mapper đã bao phủ mọi biểu mẫu.


## Bổ sung v8: dữ liệu bảng và trợ lý tài chính

Xem [FINANCIAL_ASSISTANT_WORKSPACE.md](FINANCIAL_ASSISTANT_WORKSPACE.md) cho luồng dữ liệu bảng trước/PDF bù thiếu, ánh xạ tên và cột chính xác, giữ dòng chưa tách được, định giá theo ngành, trợ lý và giới hạn kiểm thử. Chỉ thay source, không build EXE.

## Cập nhật v9: toàn văn PDF thủ công và cloud AI

Hướng dẫn hiện hành nằm trong [FINANCIAL_ASSISTANT_WORKSPACE.md](FINANCIAL_ASSISTANT_WORKSPACE.md). PDF chỉ số hóa khi người dùng chạy trên tab Số hóa PDF; giữ ba bảng, toàn bộ thuyết minh và ý kiến kiểm toán. Bản lưu v9 chỉ đủ điều kiện dọn PDF khi dữ liệu được kiểm định và capture đủ trang không còn cảnh báo chất lượng. Parser dùng lại checkpoint trang tốt, chỉ sửa trang thiếu/lỗi. Trợ lý dùng Kilo/API cloud; đã bỏ mô hình AI local.
