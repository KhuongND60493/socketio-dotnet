# PLAN-socketionet-vs-sidecar-stress-comparison

**Status:** Draft
**Created:** 2026-12-08
**Source:** SPEC-socketionet-vs-sidecar-stress-comparison.md (APPROVED)

---

## 1. Scope

Mở rộng `stress-test/` (tool đã có, không tạo tool mới) để: (a) event/ack-mode cấu hình được qua `.env`, (b) danh sách process cần monitor RAM/CPU cấu hình được (tên + pattern), thay cho 2 biến hard-code `dotnet`/`node`. Không sửa gì trong `socketionet/`, `dotnet-host/`, `node-sidecar/`.

Resolve Open Question #2 từ SPEC: `MONITOR_TARGETS` là 1 env var dạng CSV `name:pattern,name:pattern,...` (đơn giản, không cần parser phức tạp, dễ đọc trong `.env`). Default giữ đúng behavior hiện tại: `dotnet:SampleApp/bin,node:node-sidecar/server.js`.

## 2. Files Inspected

- `stress-test/src/config.js` — hiện tại export `SOCKETIO_URL`/`HOST`/`PORT`, không có event/ack config, không có monitor target config.
- `stress-test/src/index.js` — hard-code gọi `detectPid` 2 lần với tên biến `dotnetPid`/`nodeSidecarPid`, build `targets: { dotnet: dotnetPid, node: nodeSidecarPid }` cho `startMonitoring`.
- `stress-test/src/connectionPool.js` — hard-code lắng nghe `socket.on('order:status', ...)`.
- `stress-test/src/trafficGenerator.js` — hard-code emit `order:create` kèm ack callback, check `ackData.error === 'ack_timeout'`.
- `stress-test/src/chaosScenarios.js` — hard-code emit `order:create` cho cả random payload lẫn disconnect scenario (disconnect scenario không emit gì nên không cần đổi); payload scenario có ack callback + 20s timeout riêng.
- `stress-test/src/reporter.js` — `peakRam`/`peakCpu` hard-code key `dotnet`/`node`; cần tổng quát hoá để nhận bất kỳ tên process nào từ `MONITOR_TARGETS`.
- `socketionet/test/SocketIoNet.TestApp/Program.cs` — xác nhận lại: `socket.On("echo", args => ... socket.Emit("echo-reply", ...))`, không có ack; `app.Run("http://0.0.0.0:5002")`.
- `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs` — xác nhận lại: `On(eventName, Action<JsonElement[]> handler)` — handler không có ack callback param, `Emit`/`Broadcast` không nhận ackId.

## 3. Files Expected To Change

Chỉ trong `stress-test/`:

- `stress-test/src/config.js` — thêm `EVENT_NAME`, `REPLY_EVENT_NAME`, `ACK_MODE`, `MONITOR_TARGETS` (+ hàm parse).
- `stress-test/src/index.js` — build monitor targets từ `config.MONITOR_TARGETS` thay vì hard-code 2 biến.
- `stress-test/src/connectionPool.js` — lắng nghe `config.REPLY_EVENT_NAME` thay vì `'order:status'`.
- `stress-test/src/trafficGenerator.js` — nhánh theo `config.ACK_MODE`, dùng `config.EVENT_NAME` thay vì hard-code `'order:create'`.
- `stress-test/src/chaosScenarios.js` — dùng `EVENT_NAME` được truyền vào, nhánh bỏ ack-timeout khi `ackMode=false`.
- `stress-test/src/reporter.js` — `peakRam`/`peakCpu` nhận key động (object trống, tự thêm key khi gặp).
- `stress-test/.env.example` — bổ sung biến mới + 1 block ví dụ comment cho target `SocketIoNet.TestApp`.
- `stress-test/.env` — thêm giá trị default mới (giữ nguyên target hiện tại của máy là SampleApp, không đổi `SOCKETIO_HOST`/`PORT` hiện có trừ khi user tự đổi khi cần test SocketIoNet).
- `stress-test/README.md` — cập nhật bảng config + hướng dẫn 1 block ví dụ target `SocketIoNet.TestApp`.

Không file nào trong `socketionet/`, `dotnet-host/`, `node-sidecar/` bị đổi (đúng BR-1/AC-6).

## 4. Current Architecture Understanding

`stress-test/` là tool CommonJS đơn giản, 6 module tách biệt theo trách nhiệm (`config`, `processMonitor`, `connectionPool`, `trafficGenerator`, `chaosScenarios`, `reporter`) + `index.js` wire lại — đã mô tả ở PLAN trước. Thay đổi lần này là **tham số hóa thêm** (event name, ack mode, monitor targets), không đổi kiến trúc module.

`SocketIoNet.TestApp` là ASP.NET Core thuần (`Microsoft.AspNetCore.App` framework, không Exe console như `SampleApp`), tự host Engine.IO/Socket.IO qua middleware (`io.Attach(app)`) — chạy như 1 process độc lập, không spawn process con. Do đó khi stress nó, `MONITOR_TARGETS` chỉ cần 1 entry (ví dụ `dotnet:SocketIoNet.TestApp/bin`).

## 5. Design Approach

**`MONITOR_TARGETS` format:** CSV `name:pattern,name:pattern`, ví dụ default `dotnet:SampleApp/bin,node:node-sidecar/server.js`. Parse bằng `split(',').map(pair => pair.split(':'))` — đơn giản, không cần escape vì pattern không chứa `:` hoặc `,` trong các trường hợp thực tế (đường dẫn file path dùng `/`).

**`ACK_MODE`:** đọc qua helper `bool(name, fallback)` mới trong `config.js` (so sánh string `'true'`/`'false'`, fallback nếu không set).

**`trafficGenerator.start`:** nhận thêm `{ eventName, ackMode }` từ config. Nếu `ackMode`, giữ nguyên logic emit+callback hiện tại (đổi tên event cứng thành biến). Nếu không, `entry.socket.emit(eventName, payload)` (không callback) ngay sau `reporter.recordSend()` — không gọi `recordAck`/`recordError('timeout')` vì không có ack để biết.

**`connectionPool.createPool`:** nhận thêm `replyEventName`, đổi `socket.on('order:status', ...)` thành `socket.on(replyEventName, ...)` — logic tính latency qua `entry.lastSendAt` giữ nguyên (đã generic sẵn, không phụ thuộc có ack hay không).

**`chaosScenarios.startAbnormalPayload`:** nhận thêm `{ eventName, ackMode }`. Nếu `ackMode=true`, giữ nguyên logic ack-timeout 20s hiện tại. Nếu `ackMode=false`, chỉ emit payload bất thường (không callback, không timer `payloadReject`) — theo đúng BR-4, việc phát hiện vấn đề dựa vào `connectionPool`'s `disconnect` listener (đã có sẵn, ghi `unexpectedDisconnect`) nếu server crash/đóng connection sau payload đó. Không cần thêm cơ chế đếm mới.

**`reporter.js`:** đổi `peakRam`/`peakCpu` từ object hard-code `{dotnet:0, node:0}` thành object rỗng `{}`; `recordSample` tự thêm key nếu chưa có (`if (state.peakRam[processName] === undefined) state.peakRam[processName] = 0`).

**`index.js`:** parse `config.MONITOR_TARGETS` thành array `[{name, pattern}]`, loop `detectPid` cho từng entry (thay 2 lời gọi cứng `detectPid('SampleApp (.NET)', ...)`/`detectPid('node-sidecar', ...)`), build `targets` object động cho `startMonitoring`. `DOTNET_PID`/`NODE_SIDECAR_PID` override cũ (dành riêng cho 2 target quen) giữ lại nhưng chỉ áp dụng khi tên khớp `dotnet`/`node` (backward-compat); nếu target có tên khác, dùng auto-detect, không override được qua 2 biến cũ (chấp nhận hạn chế này, không mở rộng thêm cơ chế override generic vì không có trong AC).

## 6. Step-by-step Implementation

1. `config.js`: thêm hàm `bool(name, fallback)`; thêm:
   - `EVENT_NAME: process.env.EVENT_NAME || 'order:create'`
   - `REPLY_EVENT_NAME: process.env.REPLY_EVENT_NAME || 'order:status'`
   - `ACK_MODE: bool('ACK_MODE', true)`
   - `MONITOR_TARGETS: parseMonitorTargets(process.env.MONITOR_TARGETS || 'dotnet:SampleApp/bin,node:node-sidecar/server.js')` — hàm `parseMonitorTargets` trả về `[{name, pattern}]`.
2. `connectionPool.js`: sửa signature `createPool(size, url, reporter, replyEventName)`, dùng `socket.on(replyEventName, ...)` thay `'order:status'`.
3. `trafficGenerator.js`: sửa signature `start(pool, intervalMs, reporter, { eventName, ackMode })`; nhánh theo `ackMode` như Design Approach.
4. `chaosScenarios.js`: `startAbnormalPayload(pool, { intervalMs, eventName, ackMode }, reporter, log)` — nhánh theo `ackMode`. `startRandomDisconnect` không đổi (không liên quan event).
5. `reporter.js`: đổi `peakRam: {}`, `peakCpu: {}`, cập nhật `recordSample` tự khởi tạo key.
6. `index.js`:
   - Thay 2 lời gọi `detectPid` cứng bằng loop qua `config.MONITOR_TARGETS`, build `targets` object `{ [name]: pid }`.
   - Truyền `config.REPLY_EVENT_NAME` vào `createPool`.
   - Truyền `{ eventName: config.EVENT_NAME, ackMode: config.ACK_MODE }` vào `trafficGenerator.start` và `chaos.startAbnormalPayload`.
7. `.env.example`: thêm block mới:
   ```
   # EVENT_NAME=order:create
   # REPLY_EVENT_NAME=order:status
   # ACK_MODE=true
   # MONITOR_TARGETS=dotnet:SampleApp/bin,node:node-sidecar/server.js

   # --- Example profile to target SocketIoNet.TestApp instead ---
   # SOCKETIO_HOST=localhost
   # SOCKETIO_PORT=5002
   # EVENT_NAME=echo
   # REPLY_EVENT_NAME=echo-reply
   # ACK_MODE=false
   # MONITOR_TARGETS=dotnet:SocketIoNet.TestApp/bin
   ```
8. `.env`: giữ nguyên target hiện tại của máy (không tự đổi sang SocketIoNet — user tự đổi khi muốn chạy so sánh, đúng Business Rule 5 "chạy tuần tự, tự đổi").
9. `README.md`: thêm đoạn hướng dẫn "So sánh với SocketIoNet.TestApp" trỏ tới block ví dụ trong `.env.example`.

## 7. Data Model Changes

Không có.

## 8. API Changes

Không có API mới ở `SampleApp`/`SocketIoNet.TestApp`. Stress tool chỉ là client, consume event đã có sẵn ở mỗi bên.

## 9. Config Changes

- `stress-test/.env`/`.env.example` có thêm 4 biến mới: `EVENT_NAME`, `REPLY_EVENT_NAME`, `ACK_MODE`, `MONITOR_TARGETS`. Default giữ nguyên hành vi cũ (AC-5).

## 10. Test Plan

1. **Regression (AC-5):** chạy `npm start` với `.env` hiện tại (không đổi) nhắm vào `SampleApp` (port 4000) — xác nhận vẫn hoạt động như trước (100 connections, `order:create`/`order:status`, ack hoạt động, RAM/CPU 2 process `dotnet`/`node` vẫn sample đúng).
2. **SocketIoNet.TestApp (AC-1, AC-2):** sửa `.env` theo block ví dụ (port 5002, `EVENT_NAME=echo`, `REPLY_EVENT_NAME=echo-reply`, `ACK_MODE=false`, `MONITOR_TARGETS=dotnet:SocketIoNet.TestApp/bin`) — chạy `SocketIoNet.TestApp` thật, chạy stress-test, xác nhận 100/100 connect, traffic gửi `echo` liên tục, nhận `echo-reply`, latency tính được, không báo lỗi `timeout` giả (vì không có ack).
3. **Chaos (AC-3):** xác nhận trong log có random disconnect/reconnect và abnormal payload chạy được, không crash tool, không ném exception do thiếu ack callback.
4. **RAM/CPU (AC-4):** xác nhận CSV có cột `dotnet` (chỉ 1 process) với dữ liệu thật từ `SocketIoNet.TestApp`.
5. **No side effects (AC-6):** kiểm tra chỉ các file trong `stress-test/` bị đổi.

## 11. Risks

- **Thấp:** Nếu `socket.io-client` không tương thích hoàn toàn với handshake tự viết của `SocketIoNet.Core` (edge case đã note trong SPEC) → sẽ thấy ngay ở bước test #2 qua `connectError` cao — không phải lỗi thiết kế của PLAN này, chỉ cần ghi nhận lại cho user.
- **Thấp:** Override `DOTNET_PID`/`NODE_SIDECAR_PID` cũ chỉ áp dụng cho tên `dotnet`/`node` — nếu user đặt tên khác trong `MONITOR_TARGETS` thì không override được bằng 2 biến đó (hạn chế đã chấp nhận ở Design Approach, không nằm trong AC nên không cần giải quyết thêm).

## 12. Rollback Plan

Revert các file đã sửa trong `stress-test/` về bản trước (hoặc xóa các biến mới trong `.env`/`.env.example` — code đã có default giữ đúng hành vi cũ nên xóa biến cũng an toàn).

---

**PLAN saved:** `.ai/plans/PLAN-socketionet-vs-sidecar-stress-comparison.md`

**Do you approve this PLAN?**
Reply `APPROVED CODE` to proceed to implementation.
