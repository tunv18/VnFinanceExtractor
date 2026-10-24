# VnFinance Windows x64

[Tải VnFinance-Windows-Optimized.zip](https://github.com/tunv18/VnFinanceExtractor/blob/downloads/windows-optimized/downloads/VnFinance-Windows-Optimized.zip) — đăng nhập tài khoản có quyền truy cập kho, nhấn **Download raw file**.

Bản kèm .NET Desktop Runtime, lấy từ artifact Windows đã qua [kiểm tra khởi động](https://github.com/tunv18/VnFinanceExtractor/actions/runs/40126372731), commit `8b0f54401df7928b154e8d96b24a31e79a38a821`.

SHA-256 ZIP: `414c1dfc0bd75c0de3abf503eb77992b5332da22860ea5b280dd84df2fcf2011`.

Giải nén toàn bộ, chạy `Chay_VnFinance.bat`. Khi nâng cấp, giữ nguyên `data/`, SQLite, cấu hình và danh sách mã riêng; xem `HUONG_DAN_VI.txt`. Với PDF cũ, dùng Quét thư mục một lần; không tải lại chỉ vì thay bộ đọc. Thông tin chưa xác minh sẽ giữ trống, không tạo số liệu mẫu.

Nhập tay qua Tiện ích; file tổng hợp đồng bộ vào Desktop/VnFinance. PDF scan dùng OCR Windows, cần xác minh số trước khi dùng vào chỉ số. Chỉ hồ sơ đủ trường mô hình và đúng phiên bản mới cho phép bỏ qua tải lại PDF đã xóa. Chưa kiểm thử trực tiếp OCR/ngôn ngữ/tương tác Windows 11 và kho 20 GB của người dùng; KBSV chưa có endpoint/ánh xạ được xác minh, nguồn bên ngoài chưa tự bù khi thiếu metadata.
