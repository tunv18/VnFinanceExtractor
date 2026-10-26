# Liên kết VnFinanceExtractor ↔ vn_stock_data_new bằng Excel

Không cần xuất CSV hay định dạng AmiBroker. VnFinanceExtractor bổ sung sheet `VnStock Link` vào file tổng hợp đã có và tiếp tục đồng bộ file đó ra Desktop/VnFinance. VN stock đọc hợp đồng có phiên bản trong sheet này, không đoán tên các cột trình bày.

## Dùng trên cùng máy Windows

1. Biên dịch/chạy bản mới của cả hai dự án. VNFinance sẽ xuất lại tổng hợp khi nâng phiên bản; cũng có thể bấm **Mở Excel tổng hợp**. Giữ nguyên thư mục dữ liệu đang có.
2. Mặc định VN stock tìm `%USERPROFILE%/Desktop/VnFinance/BCTC_TongHop_ToanDanhMuc.xlsx` qua đường dẫn Desktop thực của Windows, gồm Desktop đã chuyển sang OneDrive.
3. Để chia sẻ hạ tầng dữ liệu, trỏ cả hai ứng dụng vào thư mục dữ liệu hiện có qua `VNFINANCE_DATA_DIR` (ví dụ `E:\VnFinanceExtractor\data`). VN stock đọc `<VNFINANCE_DATA_DIR>/extracted/BCTC_TongHop_ToanDanhMuc.xlsx`; không chép hay quét lại PDF. Giữ cấu hình BaseDirectory thực của VNFinance khớp thư mục đó. Hai ứng dụng giữ DB nghiệp vụ riêng, dùng chung file bàn giao đọc được để tránh tranh chấp ghi SQLite.
4. Nếu chỉ định riêng file, đặt `VNFINANCE_WORKBOOK_PATH` hoặc cấu hình `FinancialData:VnFinanceWorkbookPath` của VN stock thành đường dẫn file thực; đường dẫn file tường minh ưu tiên hơn thư mục chung, sau đó mới tới Desktop mặc định.
5. CloudService của VN stock kiểm tra file mỗi 30 giây, chỉ phân tích lại khi kích thước/thời gian sửa đổi thay đổi. Các yêu cầu API tài chính cũng kiểm tra cache. Đường giá/nến vẫn dùng các nguồn chứng khoán hiện có.
6. Chẩn đoán: `GET /api/MarketData/financial/local/status`; đọc lại ngay: `POST /api/MarketData/financial/local/refresh`; lịch sử nhập: `GET /api/MarketData/financial/local/history/AAA`.

Nếu VN stock chạy ở máy chủ khác, đường dẫn Desktop trên máy cá nhân không tự truy cập được. Cần chép/đồng bộ hoặc mount chính file Excel này vào máy chủ và cấu hình đường dẫn ở máy chủ. Liên kết đọc file không tự gửi dữ liệu cá nhân lên Internet và không tự triển khai dịch vụ.

## Quy tắc dữ liệu

- Sheet có `SchemaVersion`, `Symbol`, `Year`, `Quarter`, `PayloadJson`; schema là `vnfinance-vnstock-excel-v1`. Quý `0` trong hàng Excel chuyển thành `Quarter=Year`, còn quý 1–4 thành `Q1`–`Q4` trong mô hình VN stock.
- Payload khớp `VnStock.Core.Models.FinancialRatio`, gồm lịch sử kỳ, các trường đã nhận dạng của ba bảng, metadata và nguồn. Các dòng gốc chưa ánh xạ vẫn được giữ trong workbook theo kỳ/chuỗi kỳ của VNFinance; sheet liên kết không tự nhận chúng là trường tính toán.
- `*Billion` là tỷ VND; `Roe`, `Roa`, biên lợi nhuận, ROIC, NPL và chỉ tiêu phần trăm là điểm phần trăm: 15 nghĩa là 15%. Khoản tiền trong `StatementHistory.Lines` chuyển về VND; EPS giữ VND/cp và có đơn vị riêng.
- Dòng tiền/lợi nhuận trong bản năm dùng năm; bản quý của FinancialRatio dùng TTM chỉ khi đủ dữ liệu, đúng phạm vi và cơ sở. Không nhân một quý với 4. Dữ liệu quý đơn lẻ/lũy kế còn nguyên basis trong StatementHistory. ROE/ROA hiển thị dùng số dư bình quân 12 tháng từ bộ tính VNFinance.
- `DebtToEquity` là tổng nợ phải trả/VCSH; `DebtToAssets` là tổng nợ phải trả/tài sản (%), tách khỏi nợ vay. `SectorIndicators` giữ các kết quả ngành đã tính được (NIM, CASA, CoR, ROIC, CCC…), không quy đổi thành điểm Piotroski.
- Các chỉ báo thị trường hiện tại (vốn hóa/beta/lợi suất cổ tức) vẫn có thể lấy từ cache/nguồn thị trường của VN stock, có IndicatorSource riêng. Chỉ ghép P/E, P/B khi metadata kỳ/phạm vi/cơ sở khớp; không dùng chúng làm chứng cứ cho F-score.
- Chưa xác minh đơn vị, phạm vi, cơ sở kỳ hoặc số thì truyền `null`; không lấy số 0 để lấp thiếu. Không suy số cổ phiếu từ vốn góp/mệnh giá, không tự tạo P/E, P/B, beta, giá hoặc ngày công bố. Ngày tải/ghi file không phải ngày công bố.
- VN stock tự tính lại F-score theo mô hình của chính dự án từ lịch sử nhập; không tin điểm gửi sẵn. Chưa đủ 9 tiêu chí thì không tạo tổng điểm. Không áp mô hình đó cho ngân hàng/tài chính/chứng khoán/bảo hiểm.
- Dữ liệu Excel là snapshot có thể đã hồi tố, không mặc nhiên đủ tính chất point-in-time cho backtest.
- File lỗi/đang ghi hoặc schema không đúng: giữ cache hợp lệ trước, báo `read_failed`/`file_missing`; file nguồn chỉ được đọc. Workbook hợp lệ rỗng sẽ xóa snapshot nhập cũ. Không gộp số liệu khác kỳ/nguồn để lấp các trường còn thiếu.

## Kiểm tra

Có kiểm thử xuất hợp đồng và chống lọt số chưa xác minh ở dự án VNFinance. Phía VN stock có lệnh kiểm tra workbook thật `--vnfinance-excel-check <đường_dẫn.xlsx>` của LiveTest; kiểm tra cả việc giữ cache khi bản sao tệp bị hỏng. Các kiểm thử dùng dữ liệu thật, không thêm BCTC mẫu. Không chạy biên dịch/.NET trong lượt thay đổi này.
