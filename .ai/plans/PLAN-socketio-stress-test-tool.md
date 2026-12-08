# PLAN-socketio-stress-test-tool

**Status:** Draft
**Created:** 2026-12-08
**Source:** SPEC-socketio-stress-test-tool.md (APPROVED)

---

## 1. Scope

Tạo một project Node.js độc lập ở `stress-test/` (sibling của `node-sidecar/` và `dotnet-host/`), không sửa bất kỳ file nào trong 2 thư mục đó. Project mới gồm: mở 100 connection Socket.IO, stress `order:create`/`order:status`, 3 kịch bản ổn định (random disconnect/reconnect, payload bất thường, soak test theo thời gian), monitor RAM/CPU của `SampleApp` (.NET) + `node-sidecar` (Node), và report tổng hợp cuối.

Resolve các Open Questions trong SPEC như sau (quyết định kỹ thuật, không cần hỏi lại user vì đã nằm trong phạm vi "no ambiguity" mà PLAN phase phải tự quyết):
- **OQ-1 (Node.js vs k8s):** Giữ Node.js local, đúng như SPEC đã chọn — toàn hệ thống chạy trên localhost, k8s không cần thiết và tăng phạm vi không tương xứng.
- **OQ-2 (default rate/duration):** `SEND_INTERVAL_MS=200` (5 msg/giây/connection → tổng ~500 msg/giây với 100 connection, đủ tải nhưng không làm treo máy dev thông thường), `DURATION_MINUTES=5` làm default cho lần chạy thường, có thể tăng qua env var cho soak test dài hơn.
- **OQ-3 (xác định PID):** Auto-detect bằng `pgrep -f` theo command line đặc trưng (`SampleApp.dll` cho .NET process, `node-sidecar/server.js` cho Node process), có thể override bằng env var `DOTNET_PID` / `NODE_SIDECAR_PID` nếu auto-detect thất bại hoặc ra nhiều kết quả.

## 2. Files Inspected

- `node-sidecar/server.js` — xác nhận: client connect vào `SOCKETIO_PORT` (default 4000), mọi event (`socket.onAny`) được forward qua control channel; ack callback chỉ resolve khi `.NET` gửi lệnh `{type:"ack", ackId, data}`; `ACK_TIMEOUT_MS` default 15000ms thì tự trả `{error:"ack_timeout"}`.
- `dotnet-host/SampleApp/Program.cs` — xác nhận: handler duy nhất xử lý `event.EventName == "order:create"`, ack `{status:"accepted"}`, rồi `EmitToSocketAsync(e.SocketId, "order:status", {status:"cooking"})`. Event khác không được xử lý gì (không reply) — quan trọng để chọn đúng event stress.
- `dotnet-host/SocketIoSidecar/SidecarOptions.cs` — xác nhận default port 4000 (Socket.IO)/4001 (control, loopback-only, không liên quan tới stress tool vì client không bao giờ nối vào port này).
- `README.md` — xác nhận cách đo RAM/CPU khuyến nghị (`ps -o rss,pcpu -p <pid>`), và lưu ý quan trọng: *"nếu sidecar restart, toàn bộ client đang kết nối sẽ bị rớt — client cần dùng `socket.io-client` (có reconnect built-in)"* → áp dụng đúng cho kịch bản random disconnect/reconnect.
- `node-sidecar/package.json` — xác nhận dependency `socket.io: ^4.8.0` → stress tool nên dùng `socket.io-client` cùng major version (^4.8.0) để tương thích protocol.
- `node-sidecar/test/e2e-smoke.js` — tồn tại sẵn 1 ví dụ dùng `socket.io-client` kết nối thật, dùng để tham khảo cách connect/ack trong implementation (không copy logic, chỉ tham khảo pattern).

## 3. Files Expected To Change

Toàn bộ là file **mới**, nằm trong thư mục mới `stress-test/`:

- `stress-test/package.json`
- `stress-test/.gitignore` (loại trừ `node_modules/`, `*.csv`, `*.log`)
- `stress-test/src/config.js` — đọc env vars + default values
- `stress-test/src/processMonitor.js` — tìm PID + sample RAM/CPU qua `ps`
- `stress-test/src/connectionPool.js` — tạo/quản lý 100 socket.io-client connections
- `stress-test/src/trafficGenerator.js` — gửi `order:create` liên tục, đo latency
- `stress-test/src/chaosScenarios.js` — random disconnect/reconnect + payload bất thường
- `stress-test/src/reporter.js` — tổng hợp số liệu, in report cuối, ghi CSV
- `stress-test/src/index.js` — entry point, wire tất cả module trên, xử lý SIGINT
- `stress-test/README.md` — hướng dẫn chạy

Không file nào ngoài `stress-test/` bị tạo/sửa.

## 4. Current Architecture Understanding

Hệ thống test target không theo CQRS/Clean Architecture (đã xác nhận ở PLAN trước) — là 1 console app + 1 class library + 1 Node.js sidecar process, giao tiếp qua Socket.IO (client-facing) và NDJSON control channel (internal, không liên quan tới stress tool). Protocol duy nhất mà client ngoài (bao gồm stress tool) thấy được là Socket.IO chuẩn: emit event + optional ack callback, lắng nghe event server push.

Vì không có framework test load có sẵn trong repo, PLAN này thiết kế `stress-test/` như một project Node.js CommonJS đơn giản, không dùng framework load-test ngoài (k6, Artillery...) để giữ đúng yêu cầu "tự tạo project Node.js", dễ tùy biến 3 kịch bản ổn định đặc thù (disconnect ngẫu nhiên, payload bất thường, soak test) mà framework có sẵn không cover trực tiếp theo đúng ngữ cảnh protocol này.

## 5. Design Approach

**Kết nối:** Dùng `socket.io-client` (đúng engine phía client), mở 100 instance tới `SOCKETIO_URL` (default `http://localhost:4000`). Mỗi connection lưu state riêng: `sentCount`, `ackReceivedCount`, `statusReceivedCount`, `errorCount`, `lastSendTimestamp` (để tính latency round-trip khi nhận `order:status`).

**Traffic generator:** Dùng `setInterval` (hoặc `setTimeout` đệ quy để tránh chồng lệnh khi event loop bận) per-connection với `SEND_INTERVAL_MS`, emit `order:create` kèm payload tối giản hợp lệ (ví dụ `{ orderId, items: [...] }`) + ack callback đo thời gian ack về (ack latency riêng với emit→"order:status" latency, cả 2 đều ghi nhận vì cả 2 đều có ý nghĩa đo khác nhau — ack đo .NET handler xử lý nhanh tới đâu, "order:status" đo full round-trip qua lại sidecar).

**Chaos — random disconnect/reconnect:** Dùng `setInterval` ở mức global (không phải per-connection), mỗi tick (ví dụ 10s) chọn ngẫu nhiên `k` connections (ví dụ 5% của 100 = 5) đang connected, gọi `socket.disconnect()` rồi `socket.connect()` lại ngay sau một khoảng ngắn (socket.io-client tự reconnect nếu không gọi `disconnect()` một cách chủ động với `forceNew`, nhưng ở đây ta chủ động disconnect/reconnect để kiểm soát được, không phụ thuộc network-level reconnect). Ghi lại mỗi lần vào `reporter`.

**Chaos — payload bất thường:** Dùng `setInterval` riêng (ví dụ mỗi 15s), chọn 1 connection ngẫu nhiên, emit `order:create` với payload cố ý bất thường (deeply nested object, string ~1MB, hoặc field sai kiểu như `items: "not-an-array"`), có ack callback với timeout riêng (dài hơn `ACK_TIMEOUT_MS` 15s của server, ví dụ 20s) để phát hiện nếu bị treo. Toàn bộ wrap try/catch để không làm crash chính stress tool.

**Process monitor:** Tìm PID bằng `child_process.execSync('pgrep -f "SampleApp.dll"')` và `pgrep -f "node-sidecar/server.js"` lúc khởi động (retry vài lần nếu chưa tìm thấy, vì có thể developer start app sau khi stress tool start). Sau đó mỗi `SAMPLE_INTERVAL_MS` (default 5000ms), chạy `ps -o rss=,pcpu= -p <pid>` cho từng PID, parse kết quả, ghi dòng vào file CSV `stress-test/output/metrics-<timestamp>.csv` (cột: `timestamp,process,pid,rssKB,cpuPercent`).

**Reporter:** Giữ state tổng hợp trong memory (object đơn giản), cập nhật liên tục từ traffic generator + chaos modules + process monitor (giữ track giá trị peak RSS/CPU). Khi nhận `SIGINT` hoặc hết `DURATION_MINUTES`, gọi `reporter.printSummary()` (console) + `reporter.writeSummaryFile()` (JSON file trong `stress-test/output/`), rồi đóng toàn bộ connections và exit process sạch (exit code 0).

**Lý do không dùng framework có sẵn (k6/Artillery):** các kịch bản chaos (random disconnect có kiểm soát, payload bất thường tùy biến, đo riêng 2 process bên ngoài) không map tự nhiên vào DSL của các tool đó cho Socket.IO (k6 hỗ trợ WebSocket raw, không hỗ trợ sẵn Socket.IO protocol/ack) — viết trực tiếp bằng `socket.io-client` kiểm soát chính xác hơn và đúng yêu cầu "tạo giúp tôi 1 project node js".

## 6. Step-by-step Implementation

1. Tạo `stress-test/package.json`:
   ```json
   {
     "name": "sampleapp-stress-test",
     "version": "1.0.0",
     "private": true,
     "main": "src/index.js",
     "scripts": { "start": "node src/index.js" },
     "dependencies": { "socket.io-client": "^4.8.0" }
   }
   ```
2. Tạo `stress-test/.gitignore`: `node_modules/`, `output/`.
3. Tạo `stress-test/src/config.js` — export object đọc từ `process.env` với default:
   - `SOCKETIO_URL` (default `http://localhost:4000`)
   - `CONNECTIONS = 100` (hardcode, đúng BR-1 — không đọc từ env)
   - `SEND_INTERVAL_MS` (default 200)
   - `DURATION_MINUTES` (default 5)
   - `SAMPLE_INTERVAL_MS` (default 5000)
   - `CHAOS_DISCONNECT_INTERVAL_MS` (default 10000), `CHAOS_DISCONNECT_RATIO` (default 0.05)
   - `CHAOS_PAYLOAD_INTERVAL_MS` (default 15000)
   - `DOTNET_PID`, `NODE_SIDECAR_PID` (optional override, default undefined → auto-detect)
4. Tạo `stress-test/src/processMonitor.js`:
   - `findPid(pattern)` — chạy `pgrep -f <pattern>`, trả về PID đầu tiên (log warning nếu nhiều hơn 1 kết quả).
   - `startMonitoring({ dotnetPid, nodePid, intervalMs, csvPath, onSample })` — `setInterval` chạy `ps -o rss=,pcpu= -p <pid>` cho mỗi pid còn sống, parse, append CSV, gọi `onSample(processName, rssKB, cpuPercent)` để reporter cập nhật peak.
5. Tạo `stress-test/src/connectionPool.js`:
   - `createPool(size, url)` — tạo `size` instance `io(url, { reconnection: true })`, trả về array state `{ id, socket, connected, sentCount, ackCount, statusCount, errorCount }`.
   - Đăng ký sẵn listener `connect`, `disconnect`, `connect_error`, và listener `order:status` (cập nhật `statusCount` + tính latency nếu có `lastSendAt`).
6. Tạo `stress-test/src/trafficGenerator.js`:
   - `start(pool, intervalMs, reporter)` — với mỗi connection trong pool, dùng `setInterval` riêng gửi `order:create` kèm payload tối giản + ack callback đo ack latency, cập nhật `reporter`.
   - `stop()` — clear toàn bộ interval.
7. Tạo `stress-test/src/chaosScenarios.js`:
   - `startRandomDisconnect(pool, { intervalMs, ratio }, reporter)` — như Design Approach mục Chaos.
   - `startAbnormalPayload(pool, { intervalMs }, reporter)` — như Design Approach, có timeout riêng + try/catch.
   - Cả 2 return hàm `stop()` để dừng khi test kết thúc.
8. Tạo `stress-test/src/reporter.js`:
   - State: `{ totalSent, totalAckReceived, totalStatusReceived, latencies: [], errors: { timeout: 0, unexpectedDisconnect: 0, payloadReject: 0 }, peakRam: { dotnet: 0, node: 0 }, peakCpu: { dotnet: 0, node: 0 }, chaosEvents: { disconnects: 0, abnormalPayloads: 0 } }`.
   - `recordSend()`, `recordAck(latencyMs)`, `recordStatus(latencyMs)`, `recordError(type)`, `recordSample(processName, rssKB, cpuPercent)`, `recordChaosEvent(type)`.
   - `printSummary()` — console.table/log tổng kết (avg latency = mean của `latencies`).
   - `writeSummaryFile(path)` — ghi JSON tương ứng.
9. Tạo `stress-test/src/index.js`:
   - Load config, tạo thư mục `output/` nếu chưa có.
   - Tìm PID 2 process (retry tối đa ví dụ 5 lần, mỗi 2s, log rõ nếu không tìm thấy — vẫn tiếp tục chạy stress test, chỉ bỏ qua phần monitor cho process đó, đúng Edge Case trong SPEC).
   - Tạo connection pool 100, start traffic generator, start 2 chaos scenario, start process monitor.
   - `setTimeout` theo `DURATION_MINUTES` → gọi hàm `shutdown()`.
   - Handler `process.on('SIGINT', shutdown)` — gọi `shutdown()`: stop toàn bộ interval/timer, đóng tất cả socket, `reporter.printSummary()` + `writeSummaryFile()`, `process.exit(0)`.
10. Tạo `stress-test/README.md` — hướng dẫn: `cd stress-test && npm install`, cách start `SampleApp` + `node-sidecar` trước, rồi `npm start` (hoặc với env var override, ví dụ `DURATION_MINUTES=30 npm start` cho soak test dài).

## 7. Data Model Changes

Không có — không liên quan database.

## 8. API Changes

Không có API mới được thêm vào `SampleApp`/`SocketIoSidecar`/`server.js`. Stress tool chỉ là **consumer** của API Socket.IO đã có sẵn (`order:create` → ack + `order:status`).

## 9. Config Changes

- Project mới `stress-test/` có `package.json` riêng, độc lập hoàn toàn khỏi `dotnet-host/` và `node-sidecar/` (không thêm dependency nào vào 2 thư mục đó).
- Không đổi `SidecarOptions`/`SampleApp` launchSettings đã thêm ở task trước — stress tool chỉ kết nối vào port 4000 mặc định.

## 10. Test Plan

Không có unit test tự động cho công cụ load-test này (ngoài scope). Verify bằng manual steps:

1. Chạy `SampleApp` (qua Rider, dùng `launchSettings.json` đã có từ task trước) — xác nhận log `"Sidecar running..."`.
2. `cd stress-test && npm install && npm start` (dùng default: 100 connections, 5 phút).
3. Quan sát console: log số connection thành công/thất bại ngay sau khi start (AC-1).
4. Sau vài giây, quan sát log định kỳ số sent/received tăng dần, khớp nhau trừ lỗi (AC-2).
5. Sau ~10s, xác nhận log có dòng ghi nhận 1 lần random disconnect/reconnect (AC-3).
6. Sau ~15s, xác nhận log có dòng ghi nhận 1 request payload bất thường được gửi, và các connection khác vẫn tiếp tục gửi/nhận bình thường ngay sau đó (AC-4).
7. Kiểm tra file `stress-test/output/metrics-*.csv` có dữ liệu cho cả `dotnet` và `node` process (AC-5).
8. Để chạy hết 5 phút (hoặc Ctrl+C sớm) → xác nhận report tổng hợp in ra đầy đủ các field yêu cầu (AC-6).
9. `git status` ở repo root → xác nhận chỉ có file mới trong `stress-test/`, không file nào trong `dotnet-host/`/`node-sidecar/` bị đổi (AC-7).

## 11. Risks

- **Trung bình:** Nếu máy dev yếu, 100 connection + `SEND_INTERVAL_MS=200` có thể tạo tải cao hơn dự kiến cho chính Node.js process chạy stress tool (do `setInterval` × 100). Giảm bằng cách stagger thời điểm start của từng connection (không start cùng 1 tick) — sẽ áp dụng trong implementation.
- **Thấp:** `pgrep -f` có thể match nhiều hơn 1 process nếu có process khác trùng pattern — đã note cần log warning và cho phép override qua env var.
- **Thấp:** Payload bất thường (ví dụ string ~1MB) có thể vượt giới hạn mặc định của `engine.io` (`maxHttpBufferSize`, default 1MB) — nếu bị reject ở tầng transport, đây là hành vi *đúng* cần ghi nhận (không phải bug của stress tool), chỉ cần đảm bảo code bắt được lỗi này mà không crash.

## 12. Rollback Plan

Xóa toàn bộ thư mục `stress-test/`. Không ảnh hưởng gì tới `dotnet-host/` hay `node-sidecar/` vì không có file nào trong 2 thư mục đó bị thay đổi.

---

**PLAN saved:** `.ai/plans/PLAN-socketio-stress-test-tool.md`

**Do you approve this PLAN?**
Reply `APPROVED CODE` to proceed to implementation.
