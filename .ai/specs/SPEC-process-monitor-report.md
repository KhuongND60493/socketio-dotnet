# SPEC-process-monitor-report

**Status:** Draft
**Created:** 2026-12-08
**Author:** AI-assisted (ROMIO Workflow)
**Source:** Requirement Summary from /ask phase

---

## 1. Goal

Cung cấp một công cụ Python độc lập theo dõi RAM/CPU của `SampleApp` và `SampleApp2` (cùng các process con của chúng) trong lúc stress test, và sau khi dừng (Ctrl+C) tự động xuất ra các báo cáo HTML chi tiết cho từng app cộng với một báo cáo so sánh song song, phục vụ việc đánh giá/so sánh hiệu năng giữa 2 cách triển khai Socket.IO server (`node-sidecar` qua `SampleApp` vs `SocketIoNet.Core` qua `SampleApp2`).

## 2. Background / Context

Dự án hiện có `stress-test/` (Node.js) tạo tải Socket.IO vào `SampleApp` hoặc `SampleApp2`, và đã tự bỏ qua việc sample RAM/CPU khi target không chạy trên máy local (xem `IS_LOCAL_TARGET` trong `stress-test/src/config.js`). Khi stress test chạy local, công cụ đó tự dò PID qua `pgrep -f` + `ps` — chỉ phù hợp cho macOS/Linux.

Người dùng hiện đang chạy cả hai app console (`SampleApp` và `SampleApp2`) trên cùng một máy Windows để so sánh trực tiếp (xem ảnh Task Manager đính kèm: `SampleApp` có process con `Node.js JavaScript Runtime` — chính là `node-sidecar`; `SampleApp2` chạy độc lập, không có con, vì dùng `SocketIoNet.Core` nhúng thẳng vào tiến trình .NET). Người dùng cần một công cụ theo dõi + report riêng, không phụ thuộc vào `stress-test/` (Node.js) và không yêu cầu sửa `pgrep`/`ps` (vốn không chạy trên Windows).

## 3. Current Behavior

Chưa tồn tại. Hiện tại việc theo dõi RAM/CPU khi stress test chỉ có trong `stress-test/src/processMonitor.js`, dùng `pgrep -f` + `ps -o rss=,pcpu=` — chỉ chạy được trên macOS/Linux, không tách process cha/con, và không xuất report HTML (chỉ CSV + JSON summary thô).

## 4. Expected Behavior

1. Người dùng khởi động một Python app mới (thư mục riêng, độc lập với `stress-test/`), truyền vào (qua CLI args hoặc file config):
   - Danh sách process cần theo dõi, mỗi process xác định bằng: tên hiển thị (label, vd `SampleApp`, `SampleApp2`), và cách định danh — PID cụ thể (nếu người dùng biết) hoặc pattern tên process để tự động dò (nếu không truyền PID).
2. Khi khởi động, với mỗi process được theo dõi:
   - Nếu có PID truyền vào → dùng PID đó trực tiếp.
   - Nếu không có PID → tự động dò process theo tên (case-insensitive match trên tên tiến trình, vd `SampleApp`, `SampleApp2`).
   - Sau khi xác định được PID cha, tự động liệt kê và theo dõi luôn các process con hiện có và các process con phát sinh mới trong lúc chạy (vd `node` sinh ra bởi `SampleApp`).
3. App lấy mẫu định kỳ (interval cấu hình được, mặc định hợp lý vd 2–5 giây) cho mỗi process đang theo dõi (cha + từng con riêng biệt): RAM (working set / RSS), CPU% , timestamp.
4. App chạy liên tục, in log ngắn gọn ra console (process nào đang theo dõi, PID nào, có tìm thấy process con mới không, v.v.).
5. Khi người dùng nhấn Ctrl+C:
   - App dừng việc lấy mẫu ngay lập tức.
   - App xử lý toàn bộ dữ liệu đã thu thập được (kể cả khi chưa đủ mẫu) và xuất 3 file HTML vào một thư mục output (có timestamp để không ghi đè giữa các lần chạy):
     a. Report riêng cho mỗi app cha (gộp cha + toàn bộ con của nó) — hiển thị biểu đồ RAM/CPU theo thời gian tách riêng theo từng process (cha, từng con), kèm bảng tóm tắt (peak/avg/min RAM, peak/avg CPU) cho từng process.
     b. Report so sánh song song: tổng RAM/CPU (cha + tất cả con cộng lại) của từng app theo thời gian trên cùng 1 biểu đồ, kèm bảng so sánh tóm tắt (vd app nào peak RAM thấp hơn, CPU trung bình thấp hơn).
   - App in ra đường dẫn các file report đã tạo rồi thoát.

## 5. Business Rules

- BR-1: Việc theo dõi không được phụ thuộc vào `pgrep`/`ps` (không chạy trên Windows) — phải dùng cách tiếp cận cross-platform (tương đương `psutil` trong hệ sinh thái Python), hoạt động được trên cả Windows và macOS/Linux.
- BR-2: Mỗi process con phải được hiển thị tách biệt trong report chi tiết (không gộp chung số liệu cha+con thành 1 dòng), nhưng report so sánh thì tổng hợp cha+con thành 1 số liệu duy nhất mỗi app.
- BR-3: Ưu tiên PID nếu người dùng cung cấp; chỉ tự động dò theo tên khi không có PID (đúng theo thứ tự ưu tiên đã chốt ở ASK phase).
- BR-4: Nếu một process (cha hoặc con) thoát giữa chừng trong lúc đang theo dõi, phải ghi nhận lại thời điểm process đó dừng và vẫn giữ nguyên dữ liệu đã thu thập được tới thời điểm đó cho report, không làm crash toàn bộ tool hay làm mất dữ liệu của các process khác đang theo dõi.
- BR-5: Nếu không tìm thấy process theo tên lúc khởi động, phải log cảnh báo rõ ràng (tên process nào không tìm thấy) và tiếp tục theo dõi các process khác tìm được, không dừng toàn bộ chương trình.
- BR-6: Nếu Ctrl+C được nhấn trước khi có bất kỳ mẫu nào được thu thập, tool vẫn phải xuất ra report (có thể là report rỗng/ghi chú "không đủ dữ liệu") thay vì lỗi hoặc crash.
- BR-7: Công cụ này là độc lập, không sửa đổi bất kỳ file nào trong `dotnet-host/`, `node-sidecar/`, `socketionet/`, hay `stress-test/`.

## 6. System Flow

```
[Người dùng] → khởi động SampleApp + SampleApp2 (console apps, trên cùng máy)
             → khởi động Python Process Monitor (CLI, truyền PID hoặc để auto-detect theo tên)
Python Process Monitor
             → [Process Discovery] xác định PID cha cho mỗi app (từ input hoặc auto-detect theo tên)
             → [Process Discovery] liệt kê + theo dõi các process con (hiện có + phát sinh mới)
             → [Sampler] lấy mẫu định kỳ RAM/CPU cho mỗi process (cha, từng con) → lưu vào bộ nhớ/time-series
[Người dùng] → chạy stress-test (Node.js, song song) nhắm vào SampleApp/SampleApp2
[Người dùng] → nhấn Ctrl+C trên Python Process Monitor
Python Process Monitor
             → [Sampler] dừng lấy mẫu
             → [Report Generator] dựng report riêng cho SampleApp (cha+con)
             → [Report Generator] dựng report riêng cho SampleApp2 (cha+con)
             → [Report Generator] dựng report so sánh song song (tổng cha+con mỗi app)
             → ghi 3 file HTML vào thư mục output (có timestamp)
             → in đường dẫn các file report ra console, thoát
```

## 7. Input / Output

### Input

| Field | Type | Description | Required | Validation |
|-------|------|-------------|----------|------------|
| `--target` (lặp lại nhiều lần) | string | Định nghĩa 1 app cần theo dõi, dạng `label=SampleApp;pid=1234` hoặc `label=SampleApp;pattern=SampleApp` | Có, ít nhất 1 lần | Mỗi target phải có `label` và (`pid` hoặc `pattern`) |
| `--interval` | number (giây) | Chu kỳ lấy mẫu RAM/CPU | Không (mặc định hợp lý, vd 3s) | Số dương |
| `--output-dir` | string (path) | Thư mục lưu report HTML | Không (mặc định thư mục con `output/` cạnh tool) | Phải ghi được |

### Output / Response

| Field | Type | Description |
|-------|------|-------------|
| `report-<label>-<timestamp>.html` | file HTML | Report chi tiết RAM/CPU theo thời gian cho 1 app (cha + từng con tách riêng), kèm bảng tóm tắt peak/avg/min |
| `report-comparison-<timestamp>.html` | file HTML | Report so sánh song song RAM/CPU tổng (cha+con) giữa tất cả các app được theo dõi |
| Console log | text | Trạng thái theo dõi theo thời gian thực: PID tìm được/không tìm được, process con mới phát hiện, process nào đã thoát, đường dẫn report sau khi xuất |

## 8. Affected Modules

Dự án này không theo kiến trúc Clean Architecture/CQRS (đó là template mặc định chưa được điền trong `docs/project_overview.md`, không khớp với dự án thực tế). Theo cấu trúc thực tế của repo:

- [ ] Thư mục mới (độc lập): công cụ Python monitor (vd `process-monitor/`), nằm cạnh `stress-test/`, `dotnet-host/`, `node-sidecar/`, `socketionet/` ở root repo.
- [ ] Không đụng đến: `dotnet-host/SampleApp`, `dotnet-host/SampleApp2`, `node-sidecar/`, `socketionet/`, `stress-test/` — chỉ đọc thông tin process từ OS, không tương tác với mã nguồn các app này.

## 9. Edge Cases

| Scenario | Expected Behavior |
|----------|-------------------|
| PID truyền vào không tồn tại khi khởi động | Log cảnh báo rõ ràng cho target đó, bỏ qua, vẫn tiếp tục theo dõi các target khác |
| Auto-detect theo tên không tìm thấy process nào khớp | Log cảnh báo tên process nào không tìm thấy, tiếp tục theo dõi các target khác tìm được |
| Process cha bị tắt giữa chừng nhưng process con vẫn còn sống | Vẫn tiếp tục theo dõi process con cho tới khi nó cũng thoát; ghi nhận thời điểm cha thoát trong report |
| Process con mới sinh ra sau khi bắt đầu theo dõi (vd restart node-sidecar) | Tự động phát hiện và thêm vào danh sách theo dõi ở lần quét tiếp theo |
| Ctrl+C ngay sau khi khởi động, chưa có mẫu nào | Vẫn xuất report (ghi chú rõ "không đủ dữ liệu"/empty), không lỗi |
| Hai app có cùng label do người dùng đặt trùng | Validate input, báo lỗi rõ ràng ngay khi khởi động, không chạy tiếp |
| Chạy trên macOS (môi trường dev hiện tại của phần còn lại dự án) thay vì Windows | Phải hoạt động tương đương, không phụ thuộc API chỉ có trên Windows |

## 10. Acceptance Criteria

- [ ] AC-1: Chạy Python monitor với `--target label=SampleApp;pattern=SampleApp --target label=SampleApp2;pattern=SampleApp2`, cả 2 app đang chạy sẵn → tool tự tìm được PID cha cho cả 2, và tự tìm được process con `node` của `SampleApp` (nếu `node-sidecar` đang chạy).
- [ ] AC-2: Trong lúc theo dõi, chạy stress-test (Node.js) vào 1 trong 2 app → số liệu RAM/CPU lấy mẫu được phản ánh đúng mức tăng tải (có thể verify bằng mắt qua report, so với Task Manager/Activity Monitor tại cùng thời điểm).
- [ ] AC-3: Nhấn Ctrl+C sau vài phút theo dõi → tool xuất đủ 3 file HTML (report `SampleApp`, report `SampleApp2`, report so sánh), đường dẫn các file được in ra console.
- [ ] AC-4: Mở report riêng của `SampleApp` → thấy rõ số liệu RAM/CPU tách biệt giữa process cha (`SampleApp`) và process con (`node`/`node-sidecar`), không bị gộp chung.
- [ ] AC-5: Mở report so sánh → thấy biểu đồ/bảng so sánh tổng RAM/CPU (cha+con cộng lại) giữa `SampleApp` và `SampleApp2` trên cùng 1 khung nhìn.
- [ ] AC-6: Truyền PID sai (process không tồn tại) cho 1 target → tool log cảnh báo, không crash, vẫn theo dõi + xuất report cho (các) target còn lại hợp lệ.
- [ ] AC-7: Nhấn Ctrl+C ngay sau khi khởi động (trước khi có mẫu nào) → tool vẫn xuất report (không lỗi, không treo).

## 11. Out of Scope

- Không bao gồm: theo dõi process trên máy khác qua mạng (remote monitoring) — chỉ theo dõi process cùng máy.
- Không bao gồm: tích hợp/sửa đổi `stress-test/` (Node.js) hiện có.
- Không bao gồm: sửa `SampleApp`/`SampleApp2`/`SocketIoNet.Core` để expose thêm số liệu nghiệp vụ nội bộ (vd connected/messages qua `/health`) — phạm vi chỉ RAM/CPU ở mức process do OS cung cấp.
- Không bao gồm: giao diện tương tác thời gian thực (dashboard live) — chỉ report HTML tĩnh sau khi dừng.
- Không bao gồm: lưu trữ lâu dài/so sánh giữa nhiều lần chạy khác nhau (mỗi lần chạy độc lập, report riêng theo timestamp).

## 12. Open Questions

| # | Question | Impact if Wrong |
|---|----------|-----------------|
| 1 | Report so sánh có cần thêm throughput/latency (lấy từ `stress-test/` summary JSON) hay chỉ thuần RAM/CPU? | Nếu cần, phải thêm bước đọc file summary JSON của `stress-test/` làm input phụ — ảnh hưởng input/output và System Flow. Giả định hiện tại: chỉ thuần RAM/CPU theo yêu cầu ASK (không nhắc tới throughput). |
| 2 | Có cần chạy được trên nhiều máy đồng thời (vd người dùng mở nhiều instance monitor cho các lần test khác nhau) hay chỉ 1 instance tại 1 thời điểm? | Ảnh hưởng tới việc đặt tên file output / lock file. Giả định: chỉ 1 instance chạy tại 1 thời điểm, không cần cơ chế khóa đặc biệt. |
