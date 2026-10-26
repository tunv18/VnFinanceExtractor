# Ghép dữ liệu bảng CafeF khi tải toàn bộ lịch sử

Luồng này đọc bảng CafeF và dữ liệu bảng đã lưu trong SQLite. Không cần số hóa lại để ghép dòng/cột.

- **Cột:** mã chứng khoán, năm, quý hoặc năm tài chính, loại bảng, phiên bản và phạm vi báo cáo. Không ghép quý 4 với báo cáo năm, không tự coi lưu chuyển tiền tệ quý là dòng tiền quý đơn lẻ. Nếu `time` mâu thuẫn với `year/quater` hoặc loại kỳ phản hồi khác yêu cầu thì báo lỗi thay vì gán cột.
- **Dòng:** loại biểu mẫu/ngành + bảng + mã nguồn + nhãn chỉ tiêu đã chuẩn hóa cách trình bày. Không dựa vào số thứ tự dòng, không ép mã CafeF thành mã pháp lý TT200/TT99. Thêm hoặc đổi thứ tự dòng không làm dịch số sang chỉ tiêu khác. Mã/nhãn đổi nghĩa được giữ thành dòng riêng; dòng chưa có nhãn không tự nối qua nhiều năm.
- **Dòng trùng:** chưa đủ danh tính để ghép thì giữ toàn bộ trong sheet `Dong nguon cac ky`, báo `Trùng…` và để `-` ở ma trận lịch sử; không tự chọn bản đầu hoặc cộng số. Có tooltip từng ô trên giao diện và cột `Kiểm định dòng` trong Excel.
- **Phạm vi:** ưu tiên hợp nhất. Trong cùng phạm vi chọn phiên bản phủ nhiều phần của bảng hơn, rồi ưu tiên kiểm toán/soát xét. Các phần trong một bảng phải thuộc cùng phiên bản; không lấy phần tài sản của hợp nhất ghép với phần nguồn vốn riêng lẻ.
- **Dòng ngoài mẫu hiện tại:** vẫn lưu mã và giá trị gốc, kể cả cả phần dữ liệu không nằm trong template. Thiếu trường tính toán không khiến toàn bộ bảng CafeF bị thay bằng bảng nguồn phụ.
- **Ô số gốc:** hiển thị cả số đang chờ xác minh metadata; thiếu là `-`, số 0 do nguồn cung cấp là 0. Việc hiển thị nguồn không tự cấp quyền dùng số đó để tính tỷ số/định giá. Không thể kết luận một số 0 của nhà cung cấp là số thực hay placeholder nếu nguồn không phân biệt hai trường hợp.
- **Tải full:** quét sáu luồng BS/IS/CF × QUY/NAM và giữ cả kỳ cũ hơn khung năm ban đầu nếu nguồn trả về (không thêm kỳ tương lai); kiểm tra các kỳ duy nhất so với `count`. Trang trống sớm, lặp kỳ hoặc metadata không hợp lệ không được báo đã đủ lịch sử. Các kỳ hợp lệ đã nhận vẫn được lưu khi một trang khác lỗi. Không thay dữ liệu đã xác nhận/nhập tay, không ghi đè bằng bảng làm mất các dòng có số đã lưu.

Giao diện lịch sử và Excel dùng chung `StatementSeriesMapping`. Lập chỉ mục các dòng trước khi ghép; khi lưu một kỳ chỉ đọc lại kỳ đó từ SQLite, tránh đọc toàn bộ lịch sử cho từng kỳ.

## Dữ liệu đã tải về máy

Cập nhật mã nguồn và giữ nguyên thư mục dữ liệu. Mở báo cáo quý/năm hoặc nút mở Excel của mã trong phần mềm để xuất lại từ SQLite theo cách ghép mới; không phải tải lại chỉ để sửa cách hiển thị. Excel được tạo qua tệp tạm rồi thay thế, giữ tệp cũ nếu việc xuất bị lỗi/khóa. Nếu số chưa từng được lưu trong SQLite thì xuất lại không thể tự khôi phục số đó; cần lấy bổ sung từ nguồn bảng.

## Kiểm tra bằng dữ liệu thật

Bộ kiểm thử `CafeFTableMappingTests` đọc capture thật qua `VNFINANCE_TEST_CAFEF_TABLES_DIR`, không tạo số liệu BCTC mẫu. Thư mục gồm `manifest.json` (Ticker, Pages) và phản hồi JSON gốc; mỗi phần tử Pages có Statement, TimeType, Page, Url, File, Sha256. Các kiểm thử bao gồm đủ phân trang, bảo toàn từng số gốc, đổi thứ tự dòng, metadata mâu thuẫn, trùng mã, mã chứng khoán khác, phần ngoài template, xuất Excel và trang lặp có JSON thay đổi.

Đã kiểm tra hợp đồng dữ liệu độc lập trên 36 phản hồi thật của AAA: 63 quý và 18 năm cho mỗi bảng. Cả 36 phản hồi không khai báo đơn vị (`unit: null`); do đó không tự xác minh đơn vị từ độ lớn số. Kiểm tra dữ liệu nguồn và cú pháp không thay thế việc chạy C#/.NET trên bản người dùng biên dịch.
