# Cài đặt trợ lý, tra cứu và lịch sử hội thoại

Bánh răng trên cửa sổ chat mở cửa sổ cài đặt riêng theo bố cục VS Code/Kilo: thanh tìm mục và menu trái, nội dung bên phải. Khi đóng cài đặt, toàn bộ chiều rộng dành cho cuộc trò chuyện. Đây là giao diện native VNFinance dùng API tương thích/Kilo Gateway, không phải toàn bộ extension Kilo Code hay môi trường lập trình VS Code.

Các mục hoạt động:

- **Nhà cung cấp / Providers**: Kilo Gateway, API custom tương thích OpenAI, OpenRouter, Anthropic; nhập base URL HTTPS và API key. Lưu cấu hình và nạp lại có phản hồi trạng thái. Khóa vẫn bảo vệ bằng Windows DPAPI nếu bật ghi nhớ, không đưa lên GitHub.
- **Model / Models**: nhập Model ID, lấy danh sách model, kiểm tra kết nối. Dùng được API/model trả phí. Bộ lọc chỉ miễn phí mặc định tắt với cấu hình mới; cấu hình đã lưu của người dùng được giữ. Không tự đổi nhà cung cấp/model.
- **Hành vi trợ lý / Agent Behaviour**: bật/tắt công cụ đọc BCTC nhiều mã. Không giới hạn trao đổi vào mã đang mở; kiến thức chung tách khỏi dữ kiện tài chính có thời điểm/nguồn. Chỉnh dữ liệu vẫn qua biểu mẫu xác nhận mã/kỳ gốc của phiên, không sửa code hay PDF.
- **Web Tools**: bật/tắt tìm nguồn công khai qua Bing RSS. Có URL, thời điểm tra cứu và đoạn trích; không coi snippet là toàn văn hay số BCTC đã xác minh. Tính năng phụ thuộc kết nối công cụ tìm kiếm và model hỗ trợ function tools, không mặc định suy rằng mọi máy chủ LLM tự truy cập Internet.
- **Hội thoại / History**: xem nơi lưu, xuất Markdown/văn bản. Nút Lịch sử trên cửa sổ chat mở các phiên trước.
- **Ngữ cảnh / Context**: đọc dữ liệu nguồn của phiên hoặc bản chụp ngữ cảnh đã lưu; nội dung PDF chỉ từ tài liệu người dùng chọn/số hóa thủ công.

## Hỏi doanh nghiệp khác và thông tin mới

Ví dụ đang mở FPT nhưng hỏi “phân tích BCTC VIC”: model được cung cấp công cụ `lookup_financial_data` để đọc đúng mã VIC trong SQLite, rồi lấy bảng CafeF/VNDIRECT nếu thiếu hoặc được yêu cầu kiểm tra mới nhất. Dữ liệu tra trực tuyến phục vụ trả lời, không tự ghi đè mô hình/ô tài chính trong SQLite. Chỉ lưu cache nguồn như các connector hiện có. Công cụ không tải PDF hay chạy OCR.

Số liệu gốc, đơn vị, phạm vi và trạng thái chưa xác minh được giữ riêng. Model nhận lại kết quả công cụ để tiếp tục trả lời, thay vì chỉ hiển thị thông báo đã mở công cụ. OpenAI compatible/Kilo/OpenRouter dùng tool_calls/tool response; Anthropic dùng tool_use/tool_result. Mỗi câu hỏi có tối đa 4 lượt gọi model và 6 lần chạy công cụ. Khi tắt công cụ hoặc API/model không hỗ trợ, trợ lý vẫn trao đổi kiến thức chung và dữ liệu đã cung cấp; phải nêu rõ khi chưa tra được nguồn, không bịa số hiện hành.

## Tự lưu và khôi phục

Lưu tại `<thư mục dữ liệu>/assistant/conversations/<ID>.json`; metadata nhỏ nằm cạnh tệp để đọc danh sách nhanh. Tệp không chứa cấu hình nhà cung cấp hay API key của ứng dụng. Nội dung người dùng nhập trong hội thoại vẫn thuộc lịch sử của chính họ.

- Lưu câu hỏi trước khi gọi API, checkpoint khoảng một giây khi có nội dung mới, lưu kết thúc và khi đóng cửa sổ.
- Ghi tệp tạm rồi thay thế; không xóa phiên cũ khi tạo phiên mới. Phiên đang nhận câu trả lời lưu cả phần đã có và dấu bị ngắt.
- Mở trợ lý khôi phục phiên gần nhất; Phiên mới tạo ID mới. Không tự gửi lại câu hỏi của phiên bị ngắt.
- Giữ tên mã/kỳ và bản chụp ngữ cảnh cũ trong phiên lưu. Không trình bày ngữ cảnh đó như thông tin thị trường mới nhất; có thể tra lại bằng công cụ.
- Chuyển sang hội thoại cũ không mở quyền sửa dữ liệu của mã/kỳ khác. Khi lỗi lưu, báo trạng thái và giữ nội dung hiện tại trước khi chuyển phiên.

Đã kiểm tra cú pháp C#, nối sự kiện/giao diện qua kiểm tra nguồn và nhận được HTTP 200/RSS thật từ Bing trong môi trường cloud. Bổ sung .NET tests cho ghép tham số tool streaming, lượt model tiếp theo, model trả phí và snapshot hội thoại. Theo yêu cầu người dùng, **không build, không chạy .NET tests, không biên dịch EXE**; chưa kiểm thử tương tác WPF hay API trả phí bằng khóa thật của người dùng.
