# Đánh giá hoạt động, beta và định giá

Các chỉ tiêu nguồn vẫn cần đúng mã/kỳ, đơn vị, phạm vi hợp nhất/riêng lẻ, loại hình và trạng thái xác minh. Ô chưa tính được hiển thị `-`, không đổi thành 0. Đây là công cụ phân tích theo nguồn và giả định; không chứng nhận BCTC tuân thủ mọi quy định hoặc xếp hạng tín dụng.

## 1. Ngân hàng và công ty tài chính

- NIM năm/TTM = thu nhập lãi thuần / tài sản sinh lãi bình quân đầu/cuối 12 tháng. Ghi rõ bình quân hai mốc, có thể khác NIM ngân hàng công bố dùng bình quân tháng/ngày.
- CASA cuối kỳ = tiền gửi không kỳ hạn **của khách hàng** / tổng tiền gửi khách hàng. Không ghép tiền gửi liên ngân hàng hoặc suy ra từ một dòng “không kỳ hạn” không rõ phạm vi. Công ty tài chính phi ngân hàng không tự áp CASA/LDR của ngân hàng.
- CoR = chi phí dự phòng rủi ro **cho vay khách hàng** năm/TTM / dư nợ cho vay trước dự phòng bình quân 12 tháng. Giữ dấu hoàn nhập. Chi phí dự phòng chung mọi tài sản chưa đủ để thay thế số riêng cho vay.
- Có nợ xấu, bao phủ, CIR, cho vay/tiền gửi và CAR tham chiếu từ đầu vào chuyên biệt. CAR không thay bằng vốn chủ/tổng tài sản; cho vay/tiền gửi phân tích không tự đồng nhất với LDR pháp lý.

Các trường mới có trong **Bổ sung BCTC bằng tay** đúng loại hình, phục vụ khi nguồn chưa cung cấp/ánh xạ được. Chưa có dữ liệu so sánh đồng ngành/ngưỡng pháp lý theo đối tượng để tự kết luận đạt.

## 2. Doanh nghiệp phi tài chính

- ROIC = NOPAT năm/TTM / vốn đầu tư **hoạt động đã điều chỉnh** bình quân đầu/cuối 12 tháng. Không dùng LNST thay NOPAT hoặc tổng tài sản thay vốn đầu tư. NOPAT có thể lấy trực tiếp hoặc tính EBIT hoạt động chuẩn hóa trừ thuế phân bổ cho hoạt động. Vốn đầu tư có thể lấy trực tiếp hoặc tính VCSH + nợ vay ngắn/dài hạn − tiền ngoài hoạt động − tài sản ngoài hoạt động (loại trừ tiền), ở cả đầu/cuối kỳ. Mỗi thành phần cần nguồn và xác nhận, không tự coi tiền/tài sản ngoài hoạt động thiếu là 0; nhập qua biểu mẫu dữ liệu khi nguồn chưa có.
- DSO chuẩn theo doanh thu bán chịu thuần; có thêm **DSO tham chiếu theo doanh thu thuần**, ghi rõ proxy này chưa tách doanh thu thu tiền ngay/VAT/phạm vi khoản phải thu.
- DIO = tồn kho bình quân / giá vốn năm/TTM × 365.
- DPO = phải trả người bán ngắn hạn bình quân / giá trị mua hàng năm/TTM × 365. Không tự thay mua hàng bằng giá vốn, nhất là sản xuất có chi phí chuyển đổi.
- CCC = DSO bán chịu + DIO − DPO theo mua hàng. Nếu không đủ mua hàng/bán chịu, CCC để thiếu; vẫn hiển thị chỉ tiêu thành phần có cơ sở. Chỉ dùng phải thu khách hàng/phải trả người bán, không lấy toàn bộ phải thu/nợ ngắn hạn.

365 ngày là quy ước phân tích được ghi rõ; không phải chứng nhận ngày thu nợ/thanh toán thực tế. Các tỷ lệ phụ thuộc ngành và cấu trúc hợp đồng, không chấm điểm bằng một ngưỡng chung.

## 3. Cơ sở năm và TTM

`FinancialAnalysisWindow` quy tiền về VNĐ theo bằng chứng từng bảng và chỉ ghép cùng pháp nhân/phạm vi/loại hình:

- Năm: số nguồn cơ sở `Năm`.
- TTM: bốn quý cơ sở `Quý đơn lẻ`, hoặc năm trước + lũy kế hiện tại − lũy kế cùng kỳ năm trước.
- Số dư bình quân lấy cuối kỳ hiện tại và cùng kỳ năm trước; không thay số dư bình quân bằng cuối kỳ nếu thiếu đầu kỳ.
- Không nhân một quý × 4, không trộn LCTT lũy kế với KQKD quý, không cộng năm vào bốn quý.

Mô hình kỳ hiện có sử dụng năm/quý lịch. Doanh nghiệp có năm tài chính lệch lịch, thay đổi độ dài kỳ hoặc trình bày lại chưa đối chiếu phải chuẩn hóa riêng, không coi ghép theo nhãn năm/quý là đủ xác nhận cùng khoảng thời gian.

## 4. Beta và CAPM/WACC

Mở ô định giá → **Beta & chi phí vốn**. Dùng CSV **giá thật** từ nguồn đã đối chiếu:

- CSV ghép sẵn: `Date,StockAdjustedClose,BenchmarkAdjustedClose`.
- Hoặc hai CSV riêng, mỗi file: `Date,AdjustedClose`. Phần mềm giao ngày giữa hai file, không nội suy/điền giá thiếu.
- UTF-8, ngày `yyyy-MM-dd`, số thập phân dấu chấm, không phân tách hàng nghìn. Có thể có cột `Ticker`/`Symbol` và `Benchmark`; khi có, mã phải khớp lựa chọn.
- Xác nhận đúng mã, VNĐ và cùng cơ sở lợi suất: giá điều chỉnh chia tách/quyền, hoặc **total return ở cả hai chuỗi**. Không dùng stock total return với index price return rồi coi là cùng cơ sở. Việc có tên cột AdjustedClose chưa tự chứng minh cách điều chỉnh.

Beta OLS = covariance(lợi suất CP, lợi suất chỉ số) / variance(lợi suất chỉ số), có hệ số chặn. Beta không được thường niên hóa, không mặc định 1, không tự loại outlier hay tự dùng beta ngành. Hiển thị R², SE OLS, số lợi suất và khoảng ngày. Có cảnh báo lợi suất CP bằng 0/khả năng thiếu thanh khoản.

Tuần dùng tuần đã hoàn tất và mốc cùng ngày cuối tuần thực có dữ liệu; bỏ khoảng thiếu tuần. Ngày bỏ khoảng cách > 7 ngày. Chính sách mẫu mặc định 52 tuần hoặc 126 lợi suất ngày; có thể chọn 30–5000. Đây là lựa chọn mô hình, không phải tiêu chuẩn pháp lý. Chặn giá trùng ngày/không dương, ngày sau ngày định giá, giá cuối chuỗi cũ hơn 31 ngày và phương sai chỉ số bằng 0. Nên so sánh nhiều cửa sổ/chỉ số trước khi dùng beta lịch sử.

- Ke = Rf + beta × ERP, tất cả trên cơ sở năm/VNĐ phù hợp.
- WACC = Ke × E/(D+E) + Kd × (1−T) × D/(D+E).
- E = thị giá thật × CP thường lưu hành; D là **giá trị thị trường** nợ, không tự dùng toàn bộ nợ phải trả. Có nợ thì cần Kd và thuế suất biên, xem khả năng sử dụng lá chắn thuế. Có NCI/vốn ưu đãi thì bổ sung trọng số giá trị và chi phí vốn riêng, không bỏ qua hay tự áp Ke của cổ đông mẹ; D=NCI=vốn ưu đãi=0 thì WACC=Ke.
- Ngân hàng/tài chính dùng Ke cho vốn cổ đông; không áp WACC công nghiệp lên tài sản/nợ ngân hàng.

Không có chuỗi giá/nguồn phù hợp thì chưa có beta/CAPM. Có thể chủ động chọn `Manual` và ghi nguồn chiết khấu; không tự rơi về một tỷ lệ điền sẵn. Bản hiện tại nhập CSV, **chưa có bộ tải lịch sử giá CP/chỉ số đã xác minh đồng bộ tự động**. Đã đọc được VNDIRECT stock_prices/adClose nhưng endpoint chỉ số thử chưa có phản hồi phù hợp; không dùng một CP khác thay VNINDEX.

## 5. Phương pháp định giá

### Phi tài chính: DCF–FCFF

Có ba cách cung cấp dự báo:

1. FCFF 12 tháng chuẩn hóa có nguồn và tăng trưởng giả định.
2. Cầu nối: EBIT hoạt động chuẩn hóa × (1−thuế hoạt động) + khấu hao − Capex − tăng VLĐ hoạt động, sau đó dự báo tăng trưởng.
3. Nhập FCFF từng năm, cho phép các năm đầu âm, cần năm cuối dương cho terminal Gordon.

Không tự dùng LN HĐKD theo mẫu kế toán làm EBIT thuần hoạt động; không lấy CFO−Capex làm FCFF hoặc toàn bộ CFI làm Capex. Tăng trưởng cần tương ứng tái đầu tư; mô hình chưa tự dựng kế hoạch dự án/SOTP hay tính tài trợ cho mọi phân ngành.

EV = PV(FCFF từng năm) + PV[FCFF năm cuối × (1+g)/(WACC−g)]. Vốn CP thường = EV + tiền ngoài hoạt động + đầu tư ngoài hoạt động − giá trị nợ − NCI − vốn ưu đãi. Nhập các thành phần không phát sinh bằng 0 **sau khi đã đối chiếu**, tránh cộng/trừ hai lần và giữ định nghĩa vốn nhất quán.

### Tài chính: thu nhập thặng dư hoặc P/B ổn định

`ResidualIncome` dự báo nhiều năm: vốn CP thường = B0 + PV[(ROEt−Ke) × B(t−1)] + terminal residual income. ROE chuyển tuyến tính từ mức đầu dự báo về mức dài hạn. Vốn tăng theo giả định, cổ tức = lợi nhuận − tăng vốn; chặn tăng trưởng vốn vượt ROE khi chưa mô hình phát hành thêm. Giả định clean surplus cần điều chỉnh OCI, tăng vốn, cổ tức/quyền cổ đông và các khoản không đi qua lợi nhuận khi thực tế yêu cầu.

`StableJustifiedPb`: P/B = (ROE bền vững−g)/(Ke−g), dùng vốn cổ đông thường đã điều chỉnh. Nếu ROE/g ổn định và tăng vốn bằng g, mô hình residual income phải cho cùng kết quả.

Ngân hàng cần xem NIM/CASA/CoR/nợ xấu/CAR để xây ROE và vốn. Chứng khoán cần điều chỉnh NAV và tự doanh/ký quỹ; bảo hiểm cần điều chỉnh dự phòng và khả năng thanh toán. Cả hai mô hình là khung vốn cổ đông với đầu vào theo ngành, chưa thay embedded value bảo hiểm, SOTP hay mô hình tái cơ cấu/lỗ/vốn âm.

### Kết quả và kiểm tra

Giá/CP = giá trị vốn cổ đông thường / số CP; hệ số tỷ VNĐ/triệu CP chuyển đúng sang VNĐ/CP. Có bảng độ nhạy chiết khấu ±1 điểm %, g ±0,5 điểm %. Tổ hợp không hợp lệ để thiếu; không lấy trung bình tùy ý thành một “giá đúng”. Giả định g phải nhỏ hơn chiết khấu, ROE ổn định đủ điều kiện; không xuất giá dương giả khi vốn ước tính không dương.

Khi nâng cấp bộ tính, ứng dụng xuất lại file tổng hợp/Desktop một lần từ dữ liệu bảng đã lưu; Excel khóa thì giữ yêu cầu để thử lại.

Giữ nguồn, hash CSV, chuỗi giá và giả định trong file định giá. Tính beta lại từ giá, không tin một con số beta lưu sẵn. BCTC đổi kỳ/nguồn/phạm vi/dấu vân tay thì chặn giả định cũ. Chọn ngày kết thúc kỳ BCTC thực tế (quan trọng với năm tài chính lệch lịch); ngày định giá phải sau kỳ BCTC và không nằm trong tương lai, đồng thời người dùng xác nhận tài liệu đã công bố tại ngày đó. Có thể lưu hồ sơ còn thiếu để làm tiếp; lưu không đồng nghĩa định giá đã đủ dữ liệu.

## 6. Kiểm tra source

Không build EXE hay chạy .NET tests theo yêu cầu. Kiểm tra cú pháp C#/XAML handler/SQL và kiểm tra độc lập phương trình bằng Python. Thêm regression tests cho đồng nhất residual income–P/B, DCF dòng tiền âm/terminal, dữ liệu thiếu, không beta mặc định, và biến đổi đơn vị của **CSV giá thật** (`VNFINANCE_TEST_PRICE_PAIR_CSV`, tối thiểu 53 tuần hoàn tất). Kiểm thử C# mới chưa được chạy; cần kiểm thử Windows sau khi người dùng tự biên dịch.

Kiểm tra độc lập dữ liệu giá thật: VNDIRECT trả 947 mốc cho FPT và 947 mốc ETF E1VFVN30 trong khoảng truy vấn từ 2023. Dùng giao ngày và các tuần hoàn tất để so sánh OLS tuần với covariance/variance bằng Python; không đổi tên ETF thành VNINDEX, không đưa số beta này vào mặc định ứng dụng. Kiểm tra này không phải thực thi hàm C# hay chứng nhận cơ sở điều chỉnh giá của mọi nguồn.
