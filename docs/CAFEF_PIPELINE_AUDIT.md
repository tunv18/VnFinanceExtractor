# Rà lại luồng CafeF và robot trợ lý nổi

## Các commit đã rà

| Commit | Thay đổi liên quan | Kết quả rà |
|---|---|---|
| `392d596` | Bắt đầu ưu tiên nguồn bảng | Vẫn giữ nhánh tìm/tải tài liệu khi thiếu bảng |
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
- Chat gồm bong bóng theo vai, sao chép từng câu, câu hỏi gợi ý, ô soạn và Ctrl+Enter, dừng trả lời, lưu hội thoại, ngăn nguồn và Model/API.
- Thu gọn giữ cuộc trò chuyện để mở lại từ robot. Phiên mới lấy mã/kỳ đang chọn và giữ cấu hình/API key trong bộ nhớ phiên; không tự lưu khóa nếu người dùng không bật lưu.
- Mã/kỳ được giữ cố định trong từng phiên và hiển thị trên tiêu đề, tránh ghép dữ liệu hai doanh nghiệp khi đổi mã ở cửa sổ chính. Chỉnh dữ liệu vẫn qua biểu mẫu kiểm tra của ứng dụng; AI không sửa mã nguồn hay file PDF gốc.

## Kiểm tra và giới hạn

Kiểm tra cú pháp C#, nối sự kiện XAML, đường gọi cập nhật không có tìm/tải PDF, và các ràng buộc robot/chat. Bổ sung kiểm thử nguồn bảng rỗng không được gọi nguồn PDF, bảo vệ ô nhập tay và chuyển cache parser bằng capture CafeF thật. Không biên dịch, không chạy .NET tests hay kiểm thử tương tác Windows trong môi trường này; người dùng tự biên dịch.
