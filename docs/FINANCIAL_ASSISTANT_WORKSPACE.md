# VnFinance: dữ liệu bảng, đối chiếu và trợ lý tài chính

## Phạm vi thay đổi

- Cập nhật mặc định vẫn là **8 quý mục tiêu + 5 năm**. Nguồn chưa có kỳ nào thì kỳ đó vẫn còn thiếu; không thay bằng 0 hoặc âm thầm đổi thành kỳ khác.
- Desktop, CLI và tác vụ mùa báo cáo ưu tiên bảng VNDIRECT. CafeF PDF dùng cho kỳ thiếu bảng/chỉ tiêu cốt lõi. Nguồn bảng bị lỗi/chưa phân trang hết không được coi là thiếu báo cáo và không tự chuyển cả lịch sử sang tải PDF.
- Toàn bộ lịch sử dữ liệu bảng nằm trong **Tải theo mã → Phạm vi nâng cao**. Nút tải hàng loạt PDF cũ vẫn ẩn. Chỉ lấy lịch sử cho các mã người dùng nhập.
- Tab **Tiến độ từng kỳ** hiển thị trạng thái tìm nguồn, lỗi nguồn, tải PDF, số hóa, dữ liệu bảng còn xác minh. Số liệu tổng tiến độ tính trên kỳ mục tiêu, không báo 100% vì chỉ tìm thấy một phần mục tiêu. Lượt cuối lưu `last_report_acquisition.json` trong thư mục dữ liệu.

## Bảo toàn và ánh xạ BCTC

Ba bảng chính và ý kiến kiểm toán/soát xét vẫn được giữ; không số hóa phần thuyết minh. Các dòng không tách được số, dòng xuống hàng, tiêu đề, mã chưa ánh xạ và cột ngoài biểu mẫu thông thường vẫn được giữ trong dữ liệu nguồn. Điều này bảo toàn **văn bản đã nhận dạng**, không bảo đảm OCR đúng 100% hoặc tái tạo hình ảnh/ô gộp của PDF.

- `FinancialStatementMapping` dùng tên có ý nghĩa chính xác theo loại hình, thay cho so trùng một nửa từ hoặc coi mã dòng là cố định. Nguồn ghi mã 280 cho tổng tài sản thì giữ 280; không mặc định 270 luôn là tổng tài sản.
- LNST toàn doanh nghiệp, LNST thuộc công ty mẹ, lợi ích không kiểm soát và lợi nhuận chưa phân phối là các khái niệm riêng. Không dùng một chỉ tiêu thay chỉ tiêu khác.
- Tiêu đề cột, cột được dùng cho mô hình, cơ sở cuối kỳ/quý/lũy kế/năm và trạng thái ánh xạ lưu trong `StatementEvidence`. Chỉ chọn cột khi tiêu đề xác định được duy nhất và khớp kỳ. Tiêu đề/OCR chưa rõ thì vẫn giữ cột gốc, đánh dấu đầu vào cần xác minh.
- Các ô nhập tay có **giá trị xác nhận và nguồn riêng**; không sửa mất `SourceText`, các cột gốc hay mã nguồn. Ghép chuỗi kỳ không còn dùng mã trùng làm căn cứ đủ khi tên chỉ tiêu khác nghĩa.
- EPS được xác nhận theo VNĐ/CP, độc lập thang tiền triệu/tỷ của bảng KQKD.
- Workbook từng tệp giữ dòng nguồn/ô nguyên văn; workbook chuỗi kỳ có thêm `Dong nguon cac ky`. Workbook tổng hợp tiếp tục để trống đầu vào chưa xác minh, có thêm tình trạng sức khỏe và định giá theo giả định đã lưu.
- Phiên bản ánh xạ `pdf-v8`/manifest `evidence-v8:`. OCR checkpoint theo trang vẫn dùng lại được; đổi ánh xạ không buộc nhận dạng lại toàn bộ trang. Bản lưu đủ điều kiện v5–v7 vẫn tránh tải lại PDF; dọn PDF phải đáp ứng kiểm định v8 hiện hành.

## Nguồn bảng và các giới hạn cần biết

VNDIRECT tải `financial_models` và `financial_statements`, phân trang đầy đủ, giữ thứ tự/mã/tên nguồn, chọn đúng nhóm bảng BS/IS/CF; không nạp ratios/estimates/thuyết minh làm số liệu BCTC. Các model ngân hàng, chứng khoán, bảo hiểm và phi tài chính khác nhau. Một bản catalog được dùng chung trong bộ nhớ để tránh đọc JSON catalog lớn cho từng mã.

Mã `VND:12700` là mã của nhà cung cấp, không phải mã dòng 12700 theo biểu mẫu BCTC. Các giá trị `numericValue` là số nguồn; số 0 được nguồn khai báo rõ vẫn giữ nguyên, nhưng ô thiếu không sinh ra 0.

Phản hồi thực tế dùng kiểm tra chưa nêu đủ phạm vi, đơn vị và cơ sở quý/lũy kế. Vì vậy số nguồn được lưu và xuất trong `*_NguonBang.xlsx`/JSON ở trạng thái chờ xác minh, **không tự dùng để tính chỉ số**. Đủ ba bảng và chỉ tiêu cốt lõi nguồn không có nghĩa đã kiểm toán/xác minh toàn bộ số liệu. Dùng **Bổ sung BCTC bằng tay → Nạp các ô nguồn đang chờ xác minh**, chọn đơn vị, phạm vi và cơ sở KQKD/LCTT riêng, đối chiếu rồi xác nhận. Không nhập lại từng số đã có.

Phân trang lỗi giữ tệp `.partial` và checkpoint, không ghi đè bản nguồn hoàn chỉnh. Lượt bị ngắt có thể tiếp tục từ các trang đã nhận trong 6 giờ. Lượt đã hoàn tất được kiểm tra nguồn trực tiếp khi cập nhật lại. PDF tiếp tục dùng Range/If-Range với kiểm tra phản hồi trước khi nối dữ liệu.

CafeF: xử lý trường Year/Quarter/Count dạng số hoặc chuỗi, lỗi cấu trúc phản hồi, lỗi HTTP tạm thời, trang lặp; giữ các kỳ tìm được trước lỗi trang sau. Không dùng `Lnstctm` trong danh sách công bố làm LNST BCTC. Không dừng sớm chỉ vì một trang chứa kỳ cũ, và dùng ngày công bố để phân giải các bản cùng ưu tiên.

SSI/VCI/KBSV chưa có bằng chứng thực tế đầy đủ để chứng nhận mọi trường của mọi ngành. Các connector thiếu metadata chỉ cung cấp tham chiếu. Chưa thể cam kết lấy đủ lịch sử cho doanh nghiệp chưa niêm yết, nguồn thiếu, kỳ chưa công bố hoặc tài liệu không đọc được.

## Định giá và sức khỏe

Hai ô trên tổng quan mở cửa sổ phân tích:

- Phi tài chính/sản xuất: DCF FCFF chuẩn hóa, dự báo 5 năm, WACC, tăng trưởng cuối kỳ; cầu nối EV sang vốn cổ đông thường gồm tiền, đầu tư ngoài hoạt động, nợ vay, lợi ích không kiểm soát và vốn ưu đãi.
- Ngân hàng/công ty tài chính: P/B hợp lý từ ROE bền vững, chi phí vốn chủ và tăng trưởng dài hạn. Không áp FCFF/nợ vay kiểu công nghiệp.
- Chứng khoán: kịch bản P/B trên NAV điều chỉnh; ROE loại yếu tố tự doanh bất thường.
- Bảo hiểm: kịch bản P/B trên vốn điều chỉnh dự phòng. Chưa phải mô hình embedded value/actuarial.

Không đặt sẵn FCFF, ROE dự báo, WACC/Ke, g hoặc số cổ phiếu. Không lấy CFO − Capex thay FCFF, nhân quý × 4, hay lấy tổng vốn chủ gồm NCI làm vốn cổ đông thường. Thiếu đầu vào thì không có giá ước tính. Đây là các mô hình cơ sở theo giả định người dùng xác nhận; chưa có SOTP, mô hình dự án, dữ liệu thị giá/đồng ngành hoặc định giá tự động hoàn chỉnh cho mọi phân ngành.

Giả định lưu `extracted/valuation/<mã>.json`, khóa theo kỳ, phạm vi, nguồn và dấu vân tay dữ liệu. BCTC đổi phải xác nhận lại; file tổng hợp/Desktop được làm mới sau khi lưu.

Sức khỏe dùng số đã xác minh và bộ chỉ tiêu theo loại hình. Nợ xấu/CAR ngân hàng, ký quỹ/vốn khả dụng chứng khoán, bồi thường/phí được hưởng và biên thanh toán bảo hiểm không được thay bằng chỉ tiêu doanh nghiệp sản xuất. Thiếu chỉ tiêu chuyên ngành thì ghi rõ; không tạo điểm/ngưỡng pháp lý tùy ý hoặc kết luận khỏe từ dữ liệu còn thiếu.

## Trợ lý và tham khảo Anthropic

Tham khảo chính thức ngày 25/10/2026:

- [anthropics/financial-services](https://github.com/anthropics/financial-services)
- [Earnings analysis: cách trình bày và dẫn nguồn](https://github.com/anthropics/financial-services/blob/main/plugins/agent-plugins/earnings-reviewer/skills/earnings-analysis/references/best-practices.md)
- [Model Builder: quy trình dựng và kiểm tra mô hình](https://github.com/anthropics/financial-services/tree/main/managed-agent-cookbooks/model-builder)

Áp dụng cách tách lấy dữ liệu → tính toán → kiểm tra → diễn giải, truy nguồn từng số và nêu giới hạn. Không cài/chạy plugin, sao chép agent hoặc áp máy móc quy tắc US GAAP/thuế Mỹ cho doanh nghiệp Việt Nam.

**Chỉ số & phân tích → Trợ lý tài chính** có các quy trình tổng quan, chất lượng lợi nhuận, so sánh cùng kỳ, bất thường ba bảng và định giá. Chạy tại máy theo quy tắc nếu chưa dùng mô hình. Có nút dừng và lưu báo cáo; phân tích không có quyền sửa BCTC, chạy lệnh hoặc tự giao dịch.

Claude là tùy chọn. Cấu hình trên máy chạy bằng hai biến môi trường, không lưu khóa trong Git:

```powershell
$env:ANTHROPIC_API_KEY = '<khóa API của bạn>'
$env:VNFINANCE_AI_MODEL = '<tên model được tài khoản Anthropic của bạn hỗ trợ>'
```

Mở phần mềm từ môi trường đã cấu hình. Chỉ khi bật **Dùng Claude để diễn giải** và bấm **Phân tích doanh nghiệp**, ứng dụng gửi câu hỏi và gói dữ liệu đã xác minh/giả định được chọn qua Messages API. Không gửi thư mục PDF, không gửi khóa trong gói phân tích. Bản diễn giải tách riêng, luôn kèm bằng chứng/phép tính tại máy; không được ghi trở lại dữ liệu tài chính. Chưa chạy thử API Claude với khóa/model thật trong môi trường này.

## Kiểm tra đã làm và kiểm tra còn lại

Đã kiểm tra cấu trúc nguồn C#, XAML/handler, SQL truy vấn SQLite; đối chiếu độc lập phản hồi HTTP thật từ CafeF/VNDIRECT và bản OCR/PDF AAA người dùng gửi. VNDIRECT AAA Q1/2026 có 209 dòng chính: 142 BS, 26 IS, 41 CF; tổng tài sản 13.002.582.935.821 và doanh thu thuần 2.224.065.397.921 khớp PDF; LNST toàn doanh nghiệp khác phần của công ty mẹ. Bản OCR thật trang 3–10 có 294 dòng không trống để kiểm tra giữ dòng.

Thêm regression tests cho phân biệt chỉ tiêu, giữ mọi dòng nguồn thật, parser metadata CafeF và dữ liệu VNDIRECT thật. Các test thật yêu cầu:

- `VNFINANCE_TEST_AAA_OCR_CAPTURE`
- `VNFINANCE_TEST_CAFEF_CAPTURE`
- `VNFINANCE_TEST_VND_STATEMENTS` (phản hồi AAA Q1/2026)
- `VNFINANCE_TEST_VND_MODELS`

**Không build, không chạy .NET tests/Windows runtime**, theo yêu cầu chỉ sửa source. Kiểm tra cú pháp không thay cho kiểm tra biên dịch. Cần kiểm thử Windows sau khi người dùng tự build: luồng cập nhật/ngắt-tiếp tục, mở tất cả tab/nút, xác nhận đơn vị/cơ sở kỳ riêng, xuất Excel khi đang khóa, đổi kỳ sau định giá, cấu hình Claude, và PDF thật ngân hàng/chứng khoán/bảo hiểm trước khi khẳng định độ phủ đầy đủ cho các ngành đó.
