# Rà lại luồng CafeF và robot trợ lý nổi

## Các commit đã rà

| Commit | Thay đổi liên quan | Kết quả rà |
|---|---|---|
| `9ae8935` | Chuyển sang lấy bảng CafeF trực tiếp, xuất ba bảng/chỉ số theo nhiều kỳ | Bộ cập nhật không tự tải PDF; đây là mốc thay đổi kiến trúc gốc của người dùng |
| `8622e78` | Sửa thống kê kỳ có sẵn và đọc SQLite | Vẫn giữ luồng bảng CafeF; điều kiện bỏ qua còn dựa trên tổng số kỳ, không bảo đảm đúng kỳ mới nhất |
| `06b54a0` | Chặn sự kiện lúc XAML chưa tải xong | Giữ các kiểm tra IsLoaded/null trong giao diện hiện hành |
| `603adab` → `ea546aa` → `b8ce50a` | Thay đổi rồi khôi phục đường dẫn Quý/Năm | Có nhiều lần đổi tên thư mục; không được trộn với đổi nguồn dữ liệu |
| `550b5fa` | Đưa Excel toàn bộ kỳ vào BCTC_ToanBoKy | Đường mở trong Desktop đã đổi nhưng luồng ghi chưa thống nhất; nay dùng chung một hàm đường dẫn |
| `59bb922` → `2977e6a` → `aefde94` | Thêm rồi revert kiểm thử, xóa script tạm | Mã ứng dụng ở hai mốc cuối giống nhau; không phải các commit chuyển dữ liệu về PDF |
| `392d596` | Tổ chức lại nguồn bảng/đối chiếu và trợ lý | **Đã đưa trở lại nhánh tìm/tải PDF khi thiếu bảng sau mốc CafeF-only 9ae8935; đây là hồi quy của thay đổi do Codex thực hiện** |
| `b1f59c1` | Nguồn bảng CafeF, chat cloud, PDF xử lý thủ công | OCR đã thủ công, nhưng bộ cập nhật vẫn có nhánh tải PDF và nhận PDF có sẵn làm điều kiện bỏ qua |
| `d206766` | Chỉ số ngành, beta/CAPM/WACC, định giá | Không sửa đường số hóa PDF; bộ tính đọc mô hình dữ liệu bảng đã lưu |
| `23ad531` | Ghép dòng/cột lịch sử CafeF và bảo toàn bảng | Sửa trực tiếp dữ liệu CafeF; chưa loại bỏ nhánh tải PDF của bộ điều phối cũ |
| `f40bbe9` | Liên kết Excel VN stock, icon và shortcut | Không chuyển nguồn cập nhật về PDF; vẫn kế thừa bộ điều phối cũ |

## Luồng hiện hành

**Cập nhật / tải full → bảng CafeF → đối chiếu VNDIRECT → lưu SQLite và Excel → tính chỉ số từ đầu vào hợp lệ.**

- Bộ cập nhật không khởi tạo downloader PDF, không tìm/tải PDF, không liệt kê các file PDF đã tải, không dùng biên nhận số hóa PDF để đếm kỳ bảng đã có.
- Nguồn thiếu bảng: ghi rõ thiếu/chưa nhận và thử lại nguồn bảng theo lịch. Kết quả được tách thành số kỳ đã nhận, kỳ có đủ ba bảng và kỳ mục tiêu; không trộn với số tệp/số trang OCR.
- Trạng thái quét bảng dùng `table_scan_state.json`, độc lập với lịch cũ dựa trên tài liệu. Một nguồn phụ trả thành công không che lỗi phân trang CafeF.
- Cache từ parser tài liệu cũ không chặn bảng CafeF mới chỉ vì từng được parser đánh dấu đọc được. Trước khi thay, lưu mô hình cũ vào `extracted/sources/<MÃ>/before_table_update/`. Không ghi đè ô có xác nhận/nguồn bổ sung riêng; không hạ bản hợp nhất thành bản riêng lẻ.
- File PDF do người dùng tự tải; chỉ nút xử lý thủ công trên tab PDF gọi parser/OCR. Trò chuyện bảng không tự ghép thêm tài liệu PDF cũ vào ngữ cảnh mã/kỳ đang chọn.
- Một số lớp/DTO cũ giữ tên `Pdf…` để tương thích. Bộ lưu bảng chỉ dùng khóa theo kỳ và xuất Excel của coordinator, không gọi xử lý tài liệu. Có kiểm tra nguồn và kiểm thử đường nguồn rỗng để chống tái xuất hiện nhánh tải tài liệu.

Số gốc CafeF vẫn hiện ở bảng nguồn. Nếu nguồn chưa công bố đơn vị/cơ sở kỳ hoặc ô chưa được xác minh, giá trị tính chỉ số có thể còn trống; việc đó không được giải thích là “chờ số hóa PDF” và không được bù bằng số 0.

## Robot và cửa sổ chat

- Robot vector nổi trên vùng làm việc, tồn tại khi chuyển tab. Kéo để thay vị trí; lưu vị trí theo tỷ lệ khung. Bấm/Enter/Space mở cửa sổ trò chuyện dùng chung. Không nằm cố định ở tab chỉ số.
- Chuyển động nhẹ và nháy mắt; màu trạng thái đổi khi trả lời. Tôn trọng thiết lập tắt hiệu ứng Windows; không chạy mô hình AI nền.
- Chat gồm bong bóng theo vai, sao chép từng câu, câu hỏi gợi ý, ô soạn và Ctrl+Enter, dừng trả lời. Bản hiện hành chuyển nguồn/Model/API sang cửa sổ cài đặt mở bằng bánh răng và tự lưu hội thoại; xem [hướng dẫn](ASSISTANT_SETTINGS_AND_HISTORY.md).
- Thu gọn giữ cuộc trò chuyện để mở lại từ robot. Phiên mới lấy mã/kỳ đang chọn và giữ cấu hình/API key trong bộ nhớ phiên; không tự lưu khóa nếu người dùng không bật lưu.
- Mã/kỳ ban đầu hiển thị trên tiêu đề. Có thể hỏi mã khác qua công cụ tra cứu riêng, không dùng số mã này cho mã khác; hội thoại cũ giữ snapshot ngữ cảnh có thời điểm. Chỉnh dữ liệu vẫn qua biểu mẫu kiểm tra của ứng dụng; AI không sửa mã nguồn hay file PDF gốc.

## Kiểm tra và giới hạn

Kiểm tra cú pháp C#, nối sự kiện XAML, đường gọi cập nhật không có tìm/tải PDF, và các ràng buộc robot/chat. Bổ sung kiểm thử nguồn bảng rỗng không được gọi nguồn PDF, bảo vệ ô nhập tay và chuyển cache parser bằng capture CafeF thật. Không biên dịch, không chạy .NET tests hay kiểm thử tương tác Windows trong môi trường này; người dùng tự biên dịch.

## Mốc giao diện do người dùng chọn

Ngày 26/10/2026, người dùng chỉ định `2977e6a45c396708dbef0f7ab37ecf2a1725b182` làm mốc xem lại vùng dữ liệu chính. Mã ứng dụng tại `aefde94f8ff4f9e13036619d3b5f4b74e43fe5e9` giống mốc này; commit sau chỉ xóa `check_db.py`.

Khôi phục bảng danh mục theo 16 cột, thứ tự/độ rộng và tên ba tab chính của mốc đó. Thông tin độ đầy đủ/tiến độ chuyển sang tooltip của số kỳ và tab Tiến độ từng kỳ, không chèn các cột tổng rộng 740px trước chỉ tiêu tài chính. Khôi phục màu sidebar và nhãn nút cập nhật danh mục; bỏ nút AI cố định trong sidebar vì đã có robot toàn ứng dụng. Giữ các phần người dùng yêu cầu bổ sung sau mốc: robot/chat riêng, định giá/sức khỏe, toàn bộ kỳ đã lưu, nhập tay, tiến độ từng kỳ và nút shortcut. Không quay lại luồng PDF tự động, ánh xạ cũ hay nhãn TT200/đơn vị cố định. Giữ các sửa lưu trữ/kiểm thử mới trên main của Antigravity (`357284d`, `7a9b853`).

## Kết quả lần ngược từ 2977e6a về trước

Rà lịch sử từ commit gốc tới `2977e6a`, tập trung diff và mã thực thi của các mốc đổi nguồn/hiển thị/lưu trữ; không suy chức năng chỉ từ tên commit.

- Trước `9ae8935`, các mốc `438a4aa`, `1284e10` thuộc giai đoạn tải/số hóa PDF. Các phần đó không còn là thiết kế chính sau khi người dùng chuyển sang bảng CafeF. Không dùng giai đoạn PDF cũ để quyết định hành vi cập nhật hiện tại.
- `9ae8935` đưa vào CafeFFinancialClient và bảng Quý/Năm nhiều cột trong vùng chính. AutomaticReportService ghi SQLite/Excel trực tiếp từ CafeF, DownloadedFiles bằng 0. Trường source_file có tiền tố CafeF chỉ là dấu nguồn; không chứng minh có tệp PDF.
- Bộ đọc cũ chỉ hỏi pageIndex=1; full đặt pageSize/giới hạn 100. Đây chưa phải cơ chế phân trang tới hết nguồn. Đồng thời ba bảng được hỏi tuần tự. Bản hiện tại giữ phân trang, checkpoint và giới hạn đồng thời theo CPU; không khôi phục các giới hạn cũ khi khôi phục giao diện.
- Điều kiện cũ bỏ qua mã khi có hai Excel lớn hơn 2KB và tổng số kỳ trong DB >=8. Điều đó không chứng minh có đúng 8 quý + 5 năm hoặc đã có quý mới nhất. Bản hiện tại kiểm tra theo tập kỳ mục tiêu và ba bảng nguồn; không dùng kích thước Excel/PDF làm bằng chứng đã cập nhật đủ.
- Bảng lịch sử cũ ép các số tiền chia 1 tỷ, gán phạm vi Hợp nhất và nhận mã TT200 theo nhiều quy tắc code-or-name. Chỉ số cũ còn cho phép thay chi phí lãi vay bằng toàn bộ chi phí tài chính, CapEx bằng toàn bộ CFI, và suy số cổ phiếu từ vốn điều lệ/10.000. Đây là các giả định không được khôi phục: giữ mã nguồn, đơn vị/cơ sở kỳ/phạm vi có bằng chứng và tính chỉ số chuyên ngành ở mã hiện hành. Dữ liệu thiếu vẫn để trống.
- `550b5fa` sửa nơi tìm Excel toàn bộ kỳ sang BCTC_ToanBoKy, nhưng AutomaticReportService ở mốc 2977e6a còn ghi vào extracted/ToanBoKy. StructuredStatementService mới kế thừa sự lệch này. Hiện nguồn bảng, nút xuất/mở từng mã và rebuild dùng StorageConfig.GetTickerAllPeriodsWorkbookPath để cùng ghi/mở extracted/BCTC_ToanBoKy/<MÃ>_BCTC_ToanBoKy.xlsx. Các file cũ giữ nguyên.
- Sau thay đổi đường dẫn mới nhất của Antigravity (`357284d`), đoạn cleanup cũ coi bctc_nam/quy là thư mục bỏ đi có thể xóa chính hai thư mục xuất đang dùng khi rỗng. Gỡ đoạn cleanup này, giữ lựa chọn thư mục hiện hành của người dùng.

Đối chiếu source/capture thật chỉ xác nhận các phát hiện trên; không thay cho build hoặc thử tương tác Windows. Không chạy .NET tests hoặc biên dịch trong lần rà này.
