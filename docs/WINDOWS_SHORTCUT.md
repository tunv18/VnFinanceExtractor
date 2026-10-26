# Icon và shortcut Windows

Icon VNFinance dùng PNG trong giao diện và ICO nhiều kích thước 16/32/48/64/128/256 cho EXE, taskbar và shortcut. ICO được gắn qua `ApplicationIcon` khi người dùng biên dịch bản Windows.

Sau khi giải nén toàn bộ thư mục publish:

- Trong phần mềm: **Tiện ích → Tạo shortcut Desktop**.
- Hoặc chạy `Tao_shortcut_Desktop.bat` cạnh `VnFinance.exe`.

Shortcut `VNFinance.lnk` được tạo trên Desktop thực của tài khoản hiện tại (hỗ trợ OneDrive), mở EXE với thư mục làm việc đúng và icon nhúng trong EXE. Không yêu cầu quyền quản trị. Nếu chuyển thư mục ứng dụng, tạo lại shortcut để cập nhật đường dẫn. Hai script được chép vào output/publish khi tự biên dịch; không phải chép EXE ra Desktop.

Workflow Windows đã được sửa để dùng tên EXE `VnFinance.exe` tương ứng AssemblyName hiện tại. Lượt thay đổi này không chạy build hoặc workflow Windows.
