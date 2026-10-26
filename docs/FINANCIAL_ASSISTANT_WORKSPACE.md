> Cài đặt/chat hiện hành: [bánh răng, API trả phí, tra cứu nhiều mã/web và tự lưu hội thoại](ASSISTANT_SETTINGS_AND_HISTORY.md).

> Cập nhật hiện hành: lượt tải tự động/thủ công qua nút cập nhật chỉ lấy dữ liệu bảng. PDF người dùng tự tải và xử lý trên tab riêng. Trợ lý trò chuyện mở từ robot nổi toàn ứng dụng.

# VnFinance: dữ liệu bảng, đối chiếu và trợ lý tài chính

## Phạm vi thay đổi

- Cập nhật mặc định vẫn là **8 quý mục tiêu + 5 năm**. Nguồn chưa có kỳ nào thì kỳ đó vẫn còn thiếu; không thay bằng 0 hoặc âm thầm đổi thành kỳ khác.
- Desktop, CLI và tác vụ mùa báo cáo chỉ lấy bảng chi tiết CafeF và đối chiếu VNDIRECT song song. Nguồn bảng thiếu/lỗi không kích hoạt tải PDF. PDF do người dùng tự tải nếu cần, rồi xử lý thủ công tại tab Số hóa PDF.
- Toàn bộ lịch sử dữ liệu bảng nằm trong **Tải theo mã → Phạm vi nâng cao**. Nút tải hàng loạt PDF cũ vẫn ẩn. Chỉ lấy lịch sử cho các mã người dùng nhập.
- Tab **Tiến độ từng kỳ** hiển thị trạng thái nhận bảng CafeF, lỗi nguồn, kỳ thiếu và dữ liệu còn chờ xác minh. Số liệu tổng tiến độ tính trên kỳ mục tiêu, không báo 100% vì chỉ tìm thấy một phần mục tiêu. Lượt cuối lưu `last_report_acquisition.json` trong thư mục dữ liệu.

## Bảo toàn và ánh xạ BCTC

**Số hóa PDF chỉ chạy thủ công trên tab Số hóa PDF**, gồm ba bảng chính, toàn văn thuyết minh và ý kiến kiểm toán/soát xét. Chọn file chưa khởi chạy; bấm nút số hóa mới bắt đầu. Cập nhật API và khởi động ứng dụng không chạy OCR nền. Các dòng không tách được số, dòng xuống hàng, tiêu đề, mã chưa ánh xạ và cột ngoài biểu mẫu thông thường vẫn được giữ trong dữ liệu nguồn. Điều này bảo toàn **văn bản đã nhận dạng**, không bảo đảm OCR đúng 100% hoặc tái tạo hình ảnh/ô gộp của PDF.

- `FinancialStatementMapping` dùng tên có ý nghĩa chính xác theo loại hình, thay cho so trùng một nửa từ hoặc coi mã dòng là cố định. Nguồn ghi mã 280 cho tổng tài sản thì giữ 280; không mặc định 270 luôn là tổng tài sản.
- LNST toàn doanh nghiệp, LNST thuộc công ty mẹ, lợi ích không kiểm soát và lợi nhuận chưa phân phối là các khái niệm riêng. Không dùng một chỉ tiêu thay chỉ tiêu khác.
- Tiêu đề cột, cột được dùng cho mô hình, cơ sở cuối kỳ/quý/lũy kế/năm và trạng thái ánh xạ lưu trong `StatementEvidence`. Chỉ chọn cột khi tiêu đề xác định được duy nhất và khớp kỳ. Tiêu đề/OCR chưa rõ thì vẫn giữ cột gốc, đánh dấu đầu vào cần xác minh.
- Các ô nhập tay có **giá trị xác nhận và nguồn riêng**; không sửa mất `SourceText`, các cột gốc hay mã nguồn. Ghép chuỗi kỳ không còn dùng mã trùng làm căn cứ đủ khi tên chỉ tiêu khác nghĩa.
- EPS được xác nhận theo VNĐ/CP, độc lập thang tiền triệu/tỷ của bảng KQKD.
- Workbook từng tệp giữ dòng nguồn/ô nguyên văn; workbook chuỗi kỳ có thêm `Dong nguon cac ky`. Workbook tổng hợp tiếp tục để trống đầu vào chưa xác minh, có thêm tình trạng sức khỏe và định giá theo giả định đã lưu. Ô thiếu hiển thị `-`, số 0 được nguồn khai báo rõ vẫn là 0.
- Phiên bản ánh xạ `pdf-v9`/manifest `evidence-v9:`. OCR checkpoint theo trang vẫn dùng lại được; đổi ánh xạ không buộc nhận dạng lại toàn bộ trang. PDF không được tự tải lại; dọn PDF phải đáp ứng kiểm định v9 hiện hành.

## Chế độ kế toán và mã dòng nguồn

Không coi TT200 là biểu mẫu cố định cho mọi BCTC. Theo [Điều 31 TT99/2025/TT-BTC](https://thuvienphapluat.vn/van-ban/Doanh-nghiep/Thong-tu-99-2025-TT-BTC-huong-dan-Che-do-ke-toan-doanh-nghiep-565484.aspx), thông tư có hiệu lực 01/01/2026, áp dụng năm tài chính bắt đầu từ hoặc sau ngày này, thay thế TT200 cùng các văn bản nêu tại điều khoản và có ngoại lệ chuyển tiếp. Báo cáo lịch sử hoặc năm tài chính bắt đầu trước ngày đó không tự đổi chế độ chỉ vì tải/xuất bản vào năm 2026. Điều 2 quy định tổ chức tín dụng/chi nhánh ngân hàng nước ngoài thực hiện theo hướng dẫn NHNN. Các chế độ/mẫu chuyên ngành, phạm vi hợp nhất/riêng lẻ và chính sách trình bày phải xem từ báo cáo.

TT99 có Tổng cộng tài sản mã 280; mã 270 là nhóm tài sản dài hạn khác. Code giữ mã gốc, không đổi 280 sang 270, không đổi mã CafeF/VNDIRECT sang mã TT200. Hai dòng có tên trùng nhưng chưa rõ ý nghĩa không được phân giải bằng mã TT200 cũ. Bản tổng hợp không có dòng gốc dùng mã đã ghi trong bằng chứng hoặc khóa nội bộ `FIELD:<tên trường>`; không tự gán mã pháp định. Tên mới “Báo cáo tình hình tài chính hợp nhất/riêng lẻ” cũng được dùng khi nhận diện phạm vi.

Đây là ánh xạ ngữ nghĩa và kiểm tra số học, **chưa phải bộ chứng nhận tuân thủ đầy đủ các phụ lục TT99 hay toàn bộ chế độ chuyên ngành**. Các dòng chưa có trường mô hình tương ứng vẫn giữ trong bảng nguồn, không bị bỏ hoặc tự ghép sang chỉ tiêu khác.

## Nguồn bảng và các giới hạn cần biết

VNDIRECT tải `financial_models` và `financial_statements`, phân trang đầy đủ, giữ thứ tự/mã/tên nguồn, chọn đúng nhóm bảng BS/IS/CF; không nạp ratios/estimates/thuyết minh làm số liệu BCTC. Các model ngân hàng, chứng khoán, bảo hiểm và phi tài chính khác nhau. Một bản catalog được dùng chung trong bộ nhớ để tránh đọc JSON catalog lớn cho từng mã.

Mã `VND:12700` là mã của nhà cung cấp, không phải mã dòng 12700 theo biểu mẫu BCTC. Các giá trị `numericValue` là số nguồn; số 0 được nguồn khai báo rõ vẫn giữ nguyên, nhưng ô thiếu không sinh ra 0.

Phản hồi thực tế dùng kiểm tra chưa nêu đủ phạm vi, đơn vị và cơ sở quý/lũy kế. Vì vậy số nguồn được lưu và xuất trong `*_NguonBang.xlsx`/JSON ở trạng thái chờ xác minh, **không tự dùng để tính chỉ số**. Đủ ba bảng và chỉ tiêu cốt lõi nguồn không có nghĩa đã kiểm toán/xác minh toàn bộ số liệu. Dùng **Bổ sung BCTC bằng tay → Nạp các ô nguồn đang chờ xác minh**, chọn đơn vị, phạm vi và cơ sở KQKD/LCTT riêng, đối chiếu rồi xác nhận. Không nhập lại từng số đã có.

Phân trang lỗi giữ tệp `.partial` và checkpoint, không ghi đè bản nguồn hoàn chỉnh. Lượt bị ngắt có thể tiếp tục từ các trang đã nhận trong 6 giờ. Lượt đã hoàn tất được kiểm tra nguồn trực tiếp khi cập nhật lại. Luồng cập nhật không dùng bộ tải PDF; các tiện ích tải tài liệu cũ còn trong mã để tương thích và không được gọi từ Desktop/CLI cập nhật.

CafeF: xử lý trường Year/Quarter/Count dạng số hoặc chuỗi, lỗi cấu trúc phản hồi, lỗi HTTP tạm thời, trang lặp; giữ các kỳ tìm được trước lỗi trang sau. Không dùng `Lnstctm` trong danh sách công bố làm LNST BCTC. Không dừng sớm chỉ vì một trang chứa kỳ cũ, và dùng ngày công bố để phân giải các bản cùng ưu tiên.

SSI/VCI/KBSV chưa có bằng chứng thực tế đầy đủ để chứng nhận mọi trường của mọi ngành. Các connector thiếu metadata chỉ cung cấp tham chiếu. Chưa thể cam kết lấy đủ lịch sử cho doanh nghiệp chưa niêm yết, nguồn thiếu, kỳ chưa công bố hoặc tài liệu không đọc được.

## Lịch cập nhật thông minh và PDF

Tự động chỉ theo dõi kỳ quý/năm hiện hành đã mở cửa sổ công bố. Mã đã đủ ba bảng nguồn chờ cửa sổ công bố tiếp theo; không hỏi lại nguồn hằng ngày. Mã thiếu/nộp chậm hoặc nguồn lỗi dùng backoff 1–48 giờ tùy mùa/lỗi/số lần chưa có dữ liệu. Bấm cập nhật thủ công để kiểm tra nguồn ngay, mặc định 8 quý + 5 năm. Tiến độ hiển thị kỳ bảng đã nhận, kỳ đủ ba bảng, tổng kỳ mục tiêu và lỗi nguồn; không tính PDF có sẵn thành kỳ bảng đã hoàn tất.

Bộ đọc giữ tất cả dòng/cột nguồn thay vì ép doanh nghiệp vào một số dòng cố định. Báo cáo có font Unicode lỗi/TCVN3/VNI, trang ảnh hoặc nhiều dòng số không tách được sẽ được đánh dấu đọc lại chọn lọc. Các trang đã lưu tốt được dùng lại; nút sửa trang cho phép OCR lại đúng trang. Bộ OCR hiện có xoay thử để xử lý trang ngang. Toàn văn theo trang/dòng và chủ đề thuyết minh được giữ trong SQLite, workbook và tab nguồn của trợ lý. Kiểm tra chủ đề thuyết minh không đủ để kết luận gian lận.

Thay đổi parser không ép OCR lại mọi trang đã có checkpoint. Tài liệu cũ chỉ giữ ba bảng cần bổ sung các trang thuyết minh chưa lưu khi người dùng chạy số hóa thủ công. Không thể khôi phục trang chưa từng số hóa nếu PDF gốc đã bị xóa.

## Định giá và sức khỏe

Hai ô trên tổng quan mở cửa sổ phân tích. Bản bổ sung có **Beta & chi phí vốn**, TTM, CASA/CoR, ROIC/CCC, cầu nối FCFF, residual income và độ nhạy; xem [hướng dẫn hiện hành](VALUATION_AND_RISK.md). Các mô hình cơ sở:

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

**Trợ lý AI** ở thanh bên dùng chung cho ứng dụng. Trên tab **Số hóa PDF**, nút **Trò chuyện và đối chiếu thuyết minh** mở đúng PDF đã chọn, có các tab Model & API, Nguồn/trang và Đối chiếu. Mỗi cuộc trò chuyện giữ cố định mã/kỳ/tài liệu; dữ liệu thay đổi thì mở cuộc trò chuyện mới để dùng bản mới. Công thức/kiểm tra định lượng vẫn do lõi C# thực hiện, không cần mô hình ngôn ngữ tại máy.

**Đã bỏ hoàn toàn lựa chọn mô hình AI local**: không tải model, không chạy Ollama, không có server suy luận nền. Chọn **Kilo** làm mặc định, gọi gateway chính thức `https://ai-gateway.kilo.ai/api/v1`, model `kilo-auto/free`. Tích hợp API Kilo cho giao diện tài chính; không nhúng extension lập trình Kilo/Cline hoặc cấp terminal cho model. Có thể cấu hình OpenRouter, Anthropic hoặc API tương thích OpenAI qua HTTPS.

Cách dùng sau khi tự build:

1. Mở **Trợ lý AI → Model & API**.
2. Nhập khóa Kilo của tài khoản bạn, bấm **Lấy danh sách model** và chọn model.
3. Giữ **Chỉ model miễn phí** để chỉ dùng route miễn phí Kilo/OpenRouter; không tự chuyển trả phí khi hết hạn mức. Danh sách lấy từ API, giá/hạn mức và khả năng hỗ trợ tools có thể thay đổi.
4. Chọn lưu khóa nếu muốn. Khóa được Windows DPAPI mã hóa theo tài khoản người dùng, tách riêng khỏi cấu hình model; không đưa khóa vào Git hoặc bản phát hành. Máy khác cần nhập khóa của máy đó. Không cần khóa AI để tải source, tự build hoặc dùng các chức năng BCTC thông thường.

Model khác **vẫn nằm trong Kilo**: giữ **Kilo Gateway**, bấm **Nhập model khác trong Kilo**, gõ đúng Model ID được tài khoản Kilo hỗ trợ và dùng khóa Kilo. Không bắt buộc lấy danh sách; làm mới danh sách không thay Model ID nhập tay. Chế độ miễn phí chấp nhận route miễn phí hoặc model catalog Kilo công bố giá prompt/completion/request bằng 0; không suy ra miễn phí chỉ vì tự đặt tên model. Model trả phí/không xác nhận được giá cần chủ động tắt bộ lọc và kiểm tra tài khoản, không tự chuyển model.

Nếu có API của nhà cung cấp khác, dùng nút **API nhà cung cấp khác** (OpenAI compatible), nhập Base URL HTTPS hoặc URL đầy đủ `…/chat/completions`, khóa riêng và Model ID. Ứng dụng chuẩn hóa đường dẫn để không lặp `chat/completions`; không cho nhét khóa vào URL. Đây là kết nối trực tiếp tùy chọn, không phải điều kiện để dùng model khác trong Kilo. Với API không có `/models`, nhập ID thủ công vẫn dùng được. **Kiểm tra API / model** chỉ gửi câu thử, giới hạn 32 token đầu ra, không gửi BCTC; cấu hình và khóa tùy chọn lưu được dùng lại khi mở ứng dụng.

Khi gửi câu hỏi, các số đã xác minh và các đoạn tài liệu liên quan được gửi đến nhà cung cấp đã chọn. Câu trả lời yêu cầu dẫn `[F:...]`/`[PDF:Pn:Ln]`, ghi phần chưa xác minh, không suy đoán số liệu còn thiếu. Endpoint miễn phí có thể lưu nội dung theo điều khoản nhà cung cấp; không bảo đảm miễn phí không giới hạn.

Trợ lý **đọc dữ liệu ứng dụng trong phạm vi cuộc trò chuyện** và có công cụ mở **biểu mẫu chỉnh dữ liệu**. Khi câu hỏi yêu cầu cập nhật/bổ sung/sửa dữ liệu, model hỗ trợ tools có thể mở biểu mẫu đúng mã/kỳ; nút **Bổ sung / chỉnh dữ liệu BCTC** cũng mở trực tiếp được. Việc lưu cần nguồn, đơn vị, phạm vi, cơ sở quý/lũy kế/năm và xác nhận trong biểu mẫu. Chỉ sửa ô thiếu/nhập tay, ghi lịch sử SQLite, tính lại chỉ số và đồng bộ file tổng hợp/Desktop; không ghi đè bằng chứng PDF đã xác minh. **Không có quyền sửa mã nguồn, chạy lệnh, truy cập đường dẫn tùy ý hoặc sửa PDF gốc.** Hiện chưa có tự động áp đề xuất giá trị của LLM vào dữ liệu.

Tham khảo gateway chính thức: [Kilo models & providers](https://github.com/Kilo-Org/kilocode/blob/main/packages/kilo-docs/pages/gateway/models-and-providers.md). Danh sách API Kilo thực tế ngày 25/10/2026 trả 401 model, có `kilo-auto/free`, 17 model giá prompt/completion bằng 0 tại thời điểm kiểm tra. Chưa gọi chat có xác thực bằng khóa thật.

## Kiểm tra đã làm và kiểm tra còn lại

Đã kiểm tra cú pháp nguồn C#, 82 XAML/handler, SQL truy vấn SQLite và các ràng buộc không OCR tự động/không model local; đối chiếu độc lập phản hồi HTTP thật từ CafeF/VNDIRECT và bản OCR/PDF AAA người dùng gửi. VNDIRECT AAA Q1/2026 có 209 dòng chính: 142 BS, 26 IS, 41 CF; tổng tài sản 13.002.582.935.821 và doanh thu thuần 2.224.065.397.921 khớp PDF; LNST toàn doanh nghiệp khác phần của công ty mẹ. Bản OCR thật trang 3–10 có 294 dòng không trống để kiểm tra giữ dòng.

Thêm regression tests cho phân biệt chỉ tiêu, giữ mọi dòng nguồn thật, parser metadata CafeF và dữ liệu VNDIRECT thật. Các test thật yêu cầu:

- `VNFINANCE_TEST_AAA_OCR_CAPTURE`
- `VNFINANCE_TEST_CAFEF_CAPTURE`
- `VNFINANCE_TEST_VND_STATEMENTS` (phản hồi AAA Q1/2026)
- `VNFINANCE_TEST_VND_MODELS`

**Không build, không chạy .NET tests/Windows runtime**, theo yêu cầu chỉ sửa source. Kiểm tra cú pháp không thay cho kiểm tra biên dịch. Cần kiểm thử Windows sau khi người dùng tự build: luồng cập nhật/ngắt-tiếp tục, mở tất cả tab/nút, xác nhận đơn vị/cơ sở kỳ riêng, xuất Excel khi đang khóa, đổi kỳ sau định giá, cấu hình Kilo/khóa DPAPI/trò chuyện cloud/tools, và PDF thật ngân hàng/chứng khoán/bảo hiểm trước khi khẳng định độ phủ đầy đủ cho các ngành đó.
