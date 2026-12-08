# SPEC-socketio-stress-test-tool

**Status:** Draft
**Created:** 2026-12-08
**Author:** AI-assisted (ROMIO Workflow)
**Source:** Requirement Summary from /ask phase

---

## 1. Goal

Xây dựng một công cụ Node.js độc lập để stress-test `SampleApp` (qua `node-sidecar/server.js`), giả lập 100 client Socket.IO đồng thời gửi message liên tục, bao gồm các kịch bản về độ ổn định (random disconnect/reconnect, payload bất thường, soak test dài hạn), đồng thời theo dõi RAM/CPU của cả `SampleApp` (.NET) và `node-sidecar` (Node.js), và xuất report tổng hợp cuối.

## 2. Background / Context

Hệ thống hiện tại gồm 3 phần (theo README.md và code đã đọc):
- `node-sidecar/server.js` — chạy engine `socket.io` (npm) gốc, mở 2 cổng: `SOCKETIO_PORT` (mặc định 4000, client thật kết nối vào) và `CONTROL_PORT` (mặc định 4001, NDJSON control channel, chỉ loopback).
- `dotnet-host/SocketIoSidecar/SocketIoSidecarHost.cs` — spawn/giám sát process Node, dịch NDJSON thành event C#.
- `dotnet-host/SampleApp/Program.cs` — console demo: lắng nghe event `order:create` từ client, trả ack `{status:"accepted"}`, rồi emit `order:status` `{status:"cooking"}` về lại chính client đó.

README.md tự ghi chú rõ: *"Đo RAM/CPU thật: chạy sidecar này với tải giả lập gần đúng 1 store... rồi đo bằng `ps -o rss,pcpu -p <pid>` trước khi quyết định rollout — số ước lượng chưa phải số đo thật."* — đây chính là nhu cầu công cụ này giải quyết.

Hiện **chưa có** công cụ load-test nào trong repo (chỉ có `node-sidecar/test/e2e-smoke.js`, vốn là smoke test 1 client, không phải stress test).

## 3. Current Behavior

Chưa có — chưa tồn tại công cụ stress test nào trong repo. Toàn bộ flow test hiện tại chỉ dừng ở smoke test 1 connection (`node-sidecar/test/e2e-smoke.js`).

## 4. Expected Behavior

1. Thêm một project Node.js độc lập (ví dụ `stress-test/`), chạy trên cùng máy với `SampleApp` + `node-sidecar` (localhost), không yêu cầu Kubernetes/container (xem Design Decision ở mục Open Questions).
2. Công cụ mở **100 connection Socket.IO** đồng thời tới `ws://<SOCKETIO_HOST>:<SOCKETIO_PORT>` (mặc định `localhost:4000`), dùng `socket.io-client`.
3. Mỗi connection, sau khi connect thành công, liên tục emit event `order:create` (đúng event mà `SampleApp.Program.cs` đang lắng nghe) kèm callback ack, với tốc độ cố định có thể cấu hình (ví dụ qua biến môi trường), mặc định hợp lý để không làm nghẽn máy dev.
4. Công cụ lắng nghe event `order:status` phát về (do `SampleApp` emit lại sau khi nhận `order:create`) để đo round-trip và xác nhận response đúng.
5. Trong lúc stress test chạy, công cụ thực hiện thêm 3 kịch bản ổn định:
   - **Random disconnect/reconnect:** định kỳ chọn ngẫu nhiên một số connection trong 100, chủ động `disconnect()` rồi để `socket.io-client` tự reconnect (built-in), ghi log số lần disconnect/reconnect.
   - **Payload bất thường:** định kỳ gửi `order:create` với payload lớn/bất thường (object lồng sâu, string rất dài, hoặc field sai kiểu) để kiểm tra `SampleApp`/`node-sidecar` không crash và không treo quá `ACK_TIMEOUT_MS` (mặc định 15s theo `server.js`).
   - **Soak test:** cho phép chạy toàn bộ load trên trong thời gian dài (cấu hình được qua biến môi trường, ví dụ `DURATION_MINUTES`), mặc định ví dụ 5-10 phút, có thể tăng lên để phát hiện memory leak.
6. Công cụ định kỳ (ví dụ mỗi 5 giây) lấy mẫu RAM (RSS)/CPU (%CPU) của 2 process: process `dotnet` chạy `SampleApp` và process `node` chạy `server.js`, ghi vào file log/CSV (theo cách README gợi ý: `ps -o rss,pcpu -p <pid>`).
7. Khi test kết thúc (hết `DURATION_MINUTES` hoặc dừng thủ công bằng Ctrl+C), công cụ in ra report tổng hợp: tổng số message đã gửi, tổng số ack/`order:status` nhận được, latency trung bình (round-trip), số lỗi (timeout/disconnect ngoài ý muốn/payload bất thường bị reject), RAM/CPU peak của từng process.

## 5. Business Rules

- BR-1: Số connection cố định = 100, không cần tham số hóa (theo Requirement Summary, Business Rule 1).
- BR-2: Event dùng để stress phải đúng tên event mà `SampleApp` đang xử lý: `order:create` — không tạo event mới, không sửa `Program.cs`.
- BR-3: Không sửa code trong `node-sidecar/server.js`, `dotnet-host/SocketIoSidecar/`, hoặc `dotnet-host/SampleApp/` — công cụ chỉ đóng vai trò client bên ngoài.
- BR-4: Việc đo RAM/CPU phải tách biệt được rõ 2 process (`dotnet` chạy SampleApp vs `node` chạy server.js), không gộp chung một số liệu.
- BR-5: Report cuối phải xuất ra được kể cả khi test bị dừng giữa chừng (Ctrl+C) — không chỉ xuất khi chạy đủ hết `DURATION_MINUTES`.
- BR-6: Payload bất thường gửi trong kịch bản edge case không được làm công cụ test tự crash (phải tự bắt lỗi/catch khi gửi payload cố ý sai).

## 6. System Flow

```
[Developer] → [node stress-test/index.js]
  → [mở 100 socket.io-client connections → node-sidecar/server.js:SOCKETIO_PORT]
  → [server.js forward "order:create" qua NDJSON control channel → SocketIoSidecarHost]
  → [SocketIoSidecarHost raise ClientEvent → SampleApp.Program.cs handler]
  → [SampleApp gọi sidecar.AckAsync(...) + EmitToSocketAsync("order:status", ...)]
  → [server.js emit "order:status" ngược lại client] 
  → [stress-test client nhận "order:status", đo latency]

(song song)
[stress-test monitor loop] → [ps -o rss,pcpu -p <dotnet_pid>] → ghi CSV
                           → [ps -o rss,pcpu -p <node_pid>]   → ghi CSV

[Ctrl+C hoặc hết DURATION_MINUTES] → [in report tổng hợp ra console/file]
```

## 7. Input / Output

### Input

| Field | Type | Description | Required | Validation |
|-------|------|-------------|----------|------------|
| `SOCKETIO_URL` | env var (string) | Địa chỉ Socket.IO endpoint cần stress, mặc định `http://localhost:4000` | No (có default) | Phải là URL hợp lệ |
| `CONNECTIONS` | constant | Số connection, cố định = 100 theo BR-1 | Fixed | = 100 |
| `SEND_INTERVAL_MS` | env var (number) | Tần suất gửi `order:create` mỗi connection | No (có default hợp lý) | > 0 |
| `DURATION_MINUTES` | env var (number) | Thời lượng chạy test (soak test) | No (có default) | > 0 |
| `DOTNET_PID` hoặc tên process | env var / auto-detect | PID của process `SampleApp` để đo RAM/CPU | Yes (cần 1 trong 2 cách xác định) | Phải tồn tại và đang chạy |
| `NODE_SIDECAR_PID` hoặc tên process | env var / auto-detect | PID của process `node server.js` | Yes (cần 1 trong 2 cách) | Phải tồn tại và đang chạy |

### Output / Response

| Field | Type | Description |
|-------|------|-------------|
| File CSV theo thời gian (RAM/CPU) | File | Mỗi dòng: timestamp, process, RSS (KB), %CPU |
| Report tổng hợp cuối (console + file) | Text/JSON | total sent, total received/ack, avg latency, error count (theo loại: timeout, unexpected disconnect, payload reject), peak RAM/CPU mỗi process |

## 8. Affected Modules

- [ ] `dotnet-host/SampleApp/` — không thay đổi
- [ ] `dotnet-host/SocketIoSidecar/` — không thay đổi
- [ ] `node-sidecar/server.js` — không thay đổi
- [x] **Mới:** thư mục `stress-test/` ở root repo (project Node.js độc lập, có `package.json` riêng, phụ thuộc `socket.io-client`)

## 9. Edge Cases

| Scenario | Expected Behavior |
|----------|-------------------|
| `SampleApp`/`node-sidecar` chưa chạy khi stress test khởi động | Công cụ báo lỗi rõ ràng ("không connect được tới SOCKETIO_URL"), không treo vô thời hạn |
| Một connection bị `ack_timeout` (quá 15s, theo `ACK_TIMEOUT_MS` của `server.js`) | Ghi nhận là 1 lỗi loại "timeout" trong report, connection vẫn tiếp tục gửi các message sau |
| Payload bất thường khiến `SampleApp` crash toàn bộ process | Công cụ phát hiện qua việc tất cả connection đồng loạt disconnect ngoài kế hoạch + không reconnect được → ghi nhận là lỗi nghiêm trọng (critical) trong report, dừng test sớm, không tiếp tục "xịt" thêm payload lỗi |
| PID của `SampleApp` hoặc `node-sidecar` không tìm được (process đã tắt giữa test) | Dừng ghi mẫu cho process đó, log warning, các số liệu khác vẫn tiếp tục |
| Soak test chạy rất lâu (ví dụ hàng giờ) làm file CSV quá lớn | Không thuộc scope tối ưu hoá lần này — ghi nhận là limitation, không cần giải quyết trong SPEC này |
| Random disconnect trúng đúng lúc connection đó đang chờ ack | Ack sẽ bị timeout ở phía `server.js` (ghi log `ack_timeout`) — công cụ vẫn tính là lỗi "timeout" bình thường, không coi là bug riêng |

## 10. Acceptance Criteria

- [ ] AC-1: Chạy công cụ → mở thành công 100 connection đồng thời tới `node-sidecar/server.js`, xác nhận qua log số connection thành công/thất bại.
- [ ] AC-2: Mỗi connection gửi `order:create` liên tục và nhận lại `order:status` — có log/đếm được số lượng gửi/nhận khớp nhau (trừ các lỗi đã ghi nhận).
- [ ] AC-3: Trong lúc chạy, có ít nhất 1 lần random disconnect/reconnect được thực hiện và ghi log lại.
- [ ] AC-4: Có ít nhất 1 request với payload bất thường được gửi, và hệ thống (SampleApp + sidecar) không crash sau đó (các connection khác vẫn hoạt động tiếp).
- [ ] AC-5: File CSV RAM/CPU được tạo ra, có dữ liệu cho cả 2 process (`SampleApp` và `node-sidecar`), lấy mẫu đúng theo chu kỳ đã cấu hình.
- [ ] AC-6: Khi test kết thúc (hết thời gian hoặc Ctrl+C), report tổng hợp được in ra, đầy đủ: total sent, total received, avg latency, error count theo loại, peak RAM/CPU mỗi process.
- [ ] AC-7: Không có file nào trong `dotnet-host/` hoặc `node-sidecar/` (ngoài `stress-test/` mới) bị thay đổi.

## 11. Out of Scope

- Không bao gồm việc sửa `SampleApp`/`SocketIoSidecar`/`server.js` để tối ưu hiệu năng dựa trên kết quả đo.
- Không bao gồm triển khai bằng Kubernetes/container — công cụ chạy trực tiếp bằng Node.js trên máy dev (localhost), vì toàn bộ hệ thống đang test cũng chạy localhost (xem Open Question #1 nếu cần đổi hướng).
- Không bao gồm dashboard/UI trực quan (chart real-time) — chỉ log/CSV + report tổng hợp dạng text.
- Không bao gồm CI/CD integration.
- Không bao gồm tham số hóa số lượng connection khác 100.
- Không bao gồm test auth/security cho Socket.IO (hệ thống hiện chưa có middleware xác thực handshake, theo README).

## 12. Open Questions

| # | Question | Impact if Wrong |
|---|----------|-----------------|
| 1 | User đề cập "Node.js **hoặc** k8s" — SPEC này chọn hướng Node.js project chạy local vì toàn hệ thống test cũng chạy localhost. Nếu thực ra cần mô phỏng tải phân tán nhiều máy (k8s), đây sẽ là một SPEC khác hẳn (cần container hóa, orchestration). | Nếu cần k8s, toàn bộ Design Approach ở PLAN phase phải viết lại — không chỉ là script Node.js đơn giản |
| 2 | Tốc độ gửi message mặc định (`SEND_INTERVAL_MS`) và `DURATION_MINUTES` mặc định cụ thể là bao nhiêu? SPEC để giá trị này cho PLAN phase quyết định dựa trên khả năng máy dev thực tế. | Nếu chọn quá cao, có thể làm máy dev quá tải không phản ánh đúng khả năng thật của SampleApp |
| 3 | Cách xác định PID của `SampleApp` (.NET) và `node-sidecar` để đo RAM/CPU — tự động dò theo tên process/command line, hay yêu cầu developer truyền PID qua env var? | Ảnh hưởng đến độ "tự động" của công cụ — nếu chọn auto-detect sai, có thể đo nhầm process |

---

**SPEC saved:** `.ai/specs/SPEC-socketio-stress-test-tool.md`

**Do you approve this SPEC?**
Reply `APPROVED` to continue to task planning.
