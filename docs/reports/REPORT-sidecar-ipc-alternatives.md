# Khảo sát phương án thay thế để giảm chi phí serialize 2 lần (Sidecar IPC)

**Ngày:** 2026-12-08
**Liên quan:** `.ai/specs/SPEC-sidecar-reliability-and-ipc-hardening.md` (mục 4.3), tiếp nối [REPORT-socketio-dotnet-approach-comparison.md](REPORT-socketio-dotnet-approach-comparison.md).

Đây là tài liệu khảo sát thuần — **không có code nào được thay đổi** vì tài liệu này. Mục tiêu: liệt kê các phương án để giảm chi phí "serialize 2 lần" hiện tại giữa Node sidecar và .NET host, để người dùng tự quyết định hướng tiếp theo.

---

## 1. Hiện trạng

Mỗi khi một client gửi 1 event, dữ liệu đi qua **2 lần serialize/deserialize** trước khi tới business logic .NET:

```
Client → [Engine.IO/Socket.IO v4 packet, JSON] → node socket.io server (parse lần 1)
       → [NDJSON object, JSON.stringify] → TCP loopback (control channel)
       → .NET đọc line, JsonDocument.Parse (parse lần 2) → business logic
```

Chiều ngược lại (.NET → client) cũng tương tự: `JsonSerializer.Serialize` (object → JSON) → ghi TCP loopback → Node `JSON.parse` → `socket.emit(...)` (socket.io tự serialize lại thành packet thật gửi cho client) — thực chất **3 lần serialize** nếu tính cả packet cuối cùng ra client, nhưng 2 lần đầu (NDJSON ở giữa) là phần có thể tối ưu được vì đây là nội bộ hệ thống (không bắt buộc phải là JSON người đọc được).

Transport hiện tại: TCP loopback (`127.0.0.1:4001`), 1 kết nối duy nhất, text-based NDJSON (mỗi dòng 1 JSON object).

---

## 2. Phương án A — Đổi encoding, giữ nguyên kiến trúc 2 tiến trình

Thay JSON bằng 1 encoding nhị phân cho riêng control channel (không đụng tới giao thức Socket.IO thật ra ngoài client).

| Lựa chọn | Ưu điểm | Nhược điểm |
|---|---|---|
| **MessagePack** | Nhỏ gọn hơn JSON ~20-50%, serialize/deserialize nhanh hơn JSON text đáng kể (ít allocation hơn), có thư viện tốt ở cả 2 phía (`msgpack-lite`/`@msgpack/msgpack` cho Node, `MessagePack-CSharp` cho .NET) | Thêm 1 dependency mới ở cả 2 phía (ngược lại nguyên tắc hiện tại của project là không thêm dependency không cần thiết); mất khả năng đọc control channel trực tiếp bằng mắt khi debug (hiện tại `[sidecar:stdout]`/NDJSON dễ `tcpdump`/log ra xem ngay) |
| **Protobuf** | Nhanh hơn JSON, có schema tường minh (ít lỗi field typo hơn so với object literal hiện tại) | Phải định nghĩa `.proto` file, thêm bước codegen cho cả Node và .NET — tăng công sức build pipeline; overkill cho 1 kênh nội bộ chỉ 2 tiến trình cùng máy |

**Nhận xét:** Lợi ích CPU/băng thông thực tế chỉ đáng kể khi throughput rất cao (hàng chục nghìn event/giây); ở quy mô hiện tại (POS/thiết bị LAN), JSON qua loopback thường không phải bottleneck chính — cần số liệu benchmark thật trước khi quyết định đầu tư vào hướng này.

---

## 3. Phương án B — Đổi transport, giữ nguyên kiến trúc 2 tiến trình

Thay TCP loopback bằng cơ chế IPC cùng máy nhanh hơn.

| Lựa chọn | Ưu điểm | Nhược điểm |
|---|---|---|
| **Unix domain socket** (Linux/macOS) | Bỏ qua toàn bộ TCP/IP stack (không cần 3-way handshake, không qua loopback network interface ảo) → giảm latency nhỏ, giảm CPU kernel một chút | Không có trên Windows theo cùng API (`AF_UNIX` chỉ hỗ trợ đầy đủ từ Windows 10 1803+ nhưng support trong .NET/Node còn khác biệt) — nếu cần chạy Windows thì phải code 2 nhánh platform khác nhau |
| **Named pipe** (Windows) | Tương đương Unix domain socket nhưng cho Windows | Node.js hỗ trợ named pipe qua `net.createServer({ path: '\\\\.\\pipe\\...' })` nhưng cách dùng khác Unix socket — vẫn cần nhánh code riêng theo platform |
| **Cả 2 (chọn theo OS khi runtime)** | Tối ưu nhất cho từng OS | Phức tạp hơn hẳn so với 1 TCP loopback đơn giản hiện tại — thêm nhánh platform-specific, thêm bề mặt test (phải test trên cả Windows lẫn Unix) |

**Nhận xét:** Khoản tiết kiệm latency từ việc bỏ TCP/IP stack trên cùng 1 máy thường rất nhỏ (thường dưới 1ms mỗi round-trip trên phần cứng hiện đại) — khó là yếu tố quyết định trừ khi đã đo được đây thực sự là bottleneck.

---

## 4. Phương án C — Đổi kiến trúc (không chỉ đổi encoding/transport)

| Lựa chọn | Ưu điểm | Nhược điểm |
|---|---|---|
| **Bỏ hẳn hop Node — dùng lib .NET thuần** (như `SocketIoNet.Core` đã có trong repo) | Loại bỏ hoàn toàn 2 lần serialize trung gian — business logic nhận thẳng `JsonElement[]` từ packet gốc, không qua IPC nào cả | Đánh đổi lấy toàn bộ rủi ro đã nêu ở [REPORT-socketio-dotnet-approach-comparison.md](REPORT-socketio-dotnet-approach-comparison.md): tự viết lại protocol, thiếu ping-timeout enforcement, thiếu xử lý WebSocket đa frame, thiếu namespace/room/binary/adapter scale-out — đây là đánh đổi **hiệu năng lấy độ trưởng thành/an toàn protocol**, không phải chỉ là vấn đề kỹ thuật nhỏ |
| **Shared-memory ring buffer** (vd memory-mapped file giữa 2 tiến trình) | Rất nhanh (không qua syscall network/pipe mỗi message, chỉ ghi/đọc bộ nhớ) | Phức tạp hóa đáng kể: cần tự quản lý đồng bộ hoá (lock-free ring buffer, xử lý wrap-around, framing thủ công), rủi ro bug concurrency cao, gần như chắc chắn overkill so với lợi ích thực tế ở quy mô POS hiện tại |
| **Dùng `node:worker_threads` dưới dạng hybrid** (chạy Node như 1 phần của cùng tiến trình qua gọi liên ngôn ngữ) | Về lý thuyết giảm IPC | Không khả thi thực tế với .NET host (không có cầu nối trực tiếp .NET ↔ Node.js worker_threads cùng tiến trình — đây là 2 runtime hoàn toàn khác nhau, không có FFI tiêu chuẩn cho trường hợp này) — liệt kê ở đây để loại trừ, không phải đề xuất khả thi |

---

## 5. Tổng hợp — không chọn thay người dùng

| Phương án | Giảm chi phí serialize? | Độ phức tạp thêm vào | Rủi ro mới phát sinh |
|---|---|---|---|
| A. Đổi encoding (MessagePack/Protobuf) | Có, vừa phải | Thấp-vừa (thêm lib 2 phía) | Thấp — chỉ ảnh hưởng control channel nội bộ |
| B. Đổi transport (Unix socket/named pipe) | Có, nhỏ (latency) | Vừa (nhánh platform-specific) | Thấp-vừa — thêm bề mặt test đa nền tảng |
| C.1 Bỏ hẳn Node, dùng lib .NET thuần | Có, triệt để (bằng 0) | Cao (phải tự hoàn thiện protocol) | **Cao** — kế thừa toàn bộ rủi ro đã nêu ở báo cáo so sánh trước |
| C.2 Shared-memory ring buffer | Có, triệt để nhất | Rất cao | Cao — tự viết đồng bộ hoá cấp thấp |

**Khuyến nghị cách tiếp cận (không phải quyết định thay):** nếu chưa có số liệu benchmark thật cho thấy serialize/IPC là bottleneck rõ ràng (so với bottleneck khác như xử lý business logic, DB I/O...), nên **đo trước khi tối ưu** — dùng `stress-test/` + `process-monitor/` đã có sẵn trong repo để xác định xem chi phí IPC có thực sự đáng kể ở quy mô tải thật hay không, trước khi đầu tư công sức vào phương án A/B, và cân nhắc rất kỹ trước khi đi theo hướng C vì đánh đổi độ an toàn protocol là rủi ro lớn nhất trong toàn bộ bảng trên.
