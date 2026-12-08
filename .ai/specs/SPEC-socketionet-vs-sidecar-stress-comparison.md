# SPEC-socketionet-vs-sidecar-stress-comparison

**Status:** Draft
**Created:** 2026-12-08
**Author:** AI-assisted (ROMIO Workflow)
**Source:** Requirement Summary from /ask phase

---

## 1. Goal

Cho phép dùng lại công cụ stress-test Node.js đã có (`stress-test/`) để nhắm vào `socketionet/test/SocketIoNet.TestApp` (demo app dùng lib `SocketIoNet.Core` — Engine.IO v4 + Socket.IO v4 viết lại từ đầu trên ASP.NET Core), để developer tự so sánh hiệu năng/RAM-CPU/độ ổn định giữa 2 cách triển khai: `SampleApp` + `node-sidecar` (engine socket.io gốc) vs `SocketIoNet.TestApp` (tự viết lại protocol).

## 2. Background / Context

Trước đó đã có công cụ stress-test nhắm vào `SampleApp` (protocol: client emit `order:create` kèm ack, server trả ack rồi emit `order:status`). Người dùng vừa bổ sung thư mục `socketionet/` — một lib viết lại Engine.IO v4/Socket.IO v4 từ đầu (`SocketIoNet.Core`), kèm 1 project demo (`SocketIoNet.TestApp`) và 1 project stress-test tự viết riêng bằng raw `ClientWebSocket` (`SocketIoNet.StressTest`, 20 client × 50 echo message, đo p50/p95/p99 latency).

**Phát hiện quan trọng khi đọc code thực tế (khác với assumption đã chốt ở `/ask`):**
`SocketIoNet.TestApp/Program.cs` hiện tại implement protocol là `echo` (client emit, không kèm ack) → server emit lại `echo-reply`, và `broadcast`/`broadcast-reply` — **không phải** `order:create`/`order:status` như `SampleApp`. Quan trọng hơn: đọc `SocketIoNet.Core/SocketIoSocket.cs` xác nhận **lib này chưa implement ack** (`On(eventName, handler)` không truyền ack callback, `Emit`/`Broadcast` không có cơ chế ack-id) — khác hẳn với `node-sidecar` (có đầy đủ ack qua control channel). Vì vậy yêu cầu ở `/ask` ("protocol giống hệt để so sánh công bằng") **không thể đáp ứng đúng 100%** nếu không sửa code `SocketIoNet.Core`/`TestApp` — việc đó nằm ngoài phạm vi SPEC này (xem Out of Scope). SPEC này chọn hướng: tái sử dụng đúng event đã có sẵn (`echo`/`echo-reply`), và làm stress-test tool hỗ trợ **2 chế độ đo** (có ack / không ack) để vẫn so sánh được công bằng trên các khía cạnh đo được chung (throughput, latency round-trip theo event phản hồi, RAM/CPU, error rate, chaos scenarios) — xem Open Question #1 để xác nhận lại với user.

`SocketIoNet.Core` tự implement đúng chuẩn Engine.IO v4 + Socket.IO v4 (xác nhận qua `SocketIoServer.cs`: xử lý `EIO=4`, cả WebSocket và long-polling, packet format `0`/`40`/`2`/`3` chuẩn) — nghĩa là `socket.io-client` (npm) **có thể connect thẳng được** vào `SocketIoNet.TestApp`, không cần viết raw WebSocket như `SocketIoNet.StressTest` đang làm. Đây là lý do có thể tái dùng `stress-test/` (đang dùng `socket.io-client`) mà không cần viết tool riêng.

`SocketIoNet.TestApp/Program.cs` hard-code lắng nghe ở `http://0.0.0.0:5002` (`app.Run("http://0.0.0.0:5002")`) — khác port với `SampleApp`/`node-sidecar` (4000), đúng theo Business Rule 1 đã chốt ở `/ask`. `launchSettings.json` của project này có `applicationUrl` khác (`7103`/`5202`, template mặc định của ASP.NET) nhưng **không được dùng thực tế** vì `Program.cs` override bằng `app.Run(...)` tường minh.

**Khác biệt kiến trúc quan trọng cho việc so sánh:** `SampleApp` thực chất là **2 process** (`dotnet` chạy `SampleApp` + `node` chạy `node-sidecar/server.js`, do `SocketIoSidecarHost` spawn), còn `SocketIoNet.TestApp` là **1 process duy nhất** (ASP.NET Core thuần, không spawn process con nào). Đây chính là một trong những điểm so sánh có giá trị nhất của SPEC này, không phải vấn đề cần "sửa cho giống" — ngược lại, cần đo RAM/CPU theo đúng kiến trúc thật của mỗi bên.

## 3. Current Behavior

- `stress-test/` hiện tại hard-code event `order:create` (emit + ack callback) và lắng nghe event `order:status` để tính latency — xem `stress-test/src/trafficGenerator.js`, `stress-test/src/connectionPool.js`.
- `stress-test/src/config.js` hỗ trợ đổi target qua `.env`/`SOCKETIO_HOST`/`SOCKETIO_PORT`, nhưng **chưa hỗ trợ đổi tên event/chế độ ack** — không nhắm được đúng vào `SocketIoNet.TestApp` mà không sửa code.
- `stress-test/src/processMonitor.js` hiện tại tìm 2 PID cố định theo pattern `SampleApp/bin` và `node-sidecar/server.js` — không áp dụng được cho kiến trúc 1-process của `SocketIoNet.TestApp`.
- `SocketIoNet.TestApp` đã chạy được độc lập, có endpoint `/health` trả về `{status, uptime, connected, messages, clients}` — hữu ích để tool verify server sống trước khi stress.

## 4. Expected Behavior

1. Mở rộng `stress-test/` để hỗ trợ **chế độ protocol cấu hình được** qua `.env`:
   - `EVENT_NAME` (event client emit để stress — mặc định `order:create`).
   - `REPLY_EVENT_NAME` (event server push lại để đo round-trip — mặc định `order:status`).
   - `ACK_MODE` (`true`/`false` — mặc định `true`; khi `false`, traffic generator **không** gửi kèm ack callback, chỉ tính latency dựa trên `REPLY_EVENT_NAME` nhận về, giống cách `echo`/`echo-reply` hoạt động).
2. Developer tạo `stress-test/.env` riêng cho lần test `SocketIoNet.TestApp`: `SOCKETIO_HOST=localhost`, `SOCKETIO_PORT=5002`, `EVENT_NAME=echo`, `REPLY_EVENT_NAME=echo-reply`, `ACK_MODE=false`.
3. Chaos scenario "payload bất thường" vẫn gửi qua `EVENT_NAME` đã cấu hình (không hard-code `order:create`), với cùng mục tiêu test (payload lớn/sai kiểu).
4. Process monitor hỗ trợ cấu hình **danh sách process cần theo dõi** linh hoạt hơn, thay vì hard-code đúng 2 pattern cho `SampleApp`/`node-sidecar`:
   - Với `SampleApp`: giữ hành vi hiện tại (2 process: `SampleApp/bin` + `node-sidecar/server.js`).
   - Với `SocketIoNet.TestApp`: chỉ 1 process cần theo dõi, pattern mới ví dụ `SocketIoNet.TestApp/bin` (tương tự cách đã fix cho `SampleApp` — match cả dạng apphost thuần và `dotnet exec .../*.dll`).
5. Developer chạy tuần tự: `npm start` nhắm vào `SampleApp` (lấy report), đổi `.env` sang `SocketIoNet.TestApp` (đổi port + `EVENT_NAME`/`REPLY_EVENT_NAME`/`ACK_MODE`), `npm start` lại (lấy report thứ 2).
6. Developer tự so sánh 2 file report JSON đã có — không cần thêm tool so sánh tự động (theo Business Rule 5/Assumption đã chốt).

## 5. Business Rules

- BR-1: Không sửa code trong `socketionet/src/SocketIoNet.Core/` hoặc `socketionet/test/SocketIoNet.TestApp/` — chỉ thay đổi trong `stress-test/` để nó linh hoạt nhắm vào protocol đã có sẵn.
- BR-2: Khi `ACK_MODE=false`, traffic generator không được coi việc thiếu ack là lỗi (`timeout`) — chỉ tính latency dựa trên `REPLY_EVENT_NAME`, và không ghi nhận lỗi nếu không có cơ chế ack ở phía server.
- BR-3: Giữ nguyên hành vi mặc định hiện tại (`EVENT_NAME=order:create`, `REPLY_EVENT_NAME=order:status`, `ACK_MODE=true`) khi không cấu hình gì khác — không phá vỡ khả năng stress `SampleApp` như cũ.
- BR-4: Chaos scenario "abnormal payload" khi `ACK_MODE=false` không dùng ack-timeout để phát hiện "payload reject" (vì không có ack) — thay vào đó chỉ dựa vào việc connection có bị unexpected-disconnect sau khi gửi payload bất thường hay không.
- BR-5: Process monitor pattern cho từng target phải cấu hình được qua `.env` (không hard-code 2 PID cố định trong code), để hỗ trợ kiến trúc 1-process (`SocketIoNet.TestApp`) lẫn 2-process (`SampleApp`+`node-sidecar`) mà không cần sửa code mỗi lần đổi target.

## 6. System Flow

```
[Developer] → [stress-test/.env: target SocketIoNet.TestApp, EVENT_NAME=echo, ACK_MODE=false]
  → [npm start]
  → [100 socket.io-client connections → SocketIoNet.TestApp:5002/socket.io]
  → [SocketIoNet.Core (EIO4/SIO4 handshake) → SocketIoSocket.On("echo", ...)]
  → [TestApp Program.cs: socket.Emit("echo-reply", ...)]
  → [stress-test client nhận "echo-reply" → tính latency, không chờ ack]
  → [report tổng hợp: so sánh được với report đã có của SampleApp]
```

## 7. Input / Output

### Input

| Field | Type | Description | Required | Validation |
|-------|------|-------------|----------|------------|
| `EVENT_NAME` | env var (string) | Event client emit để stress | No (default `order:create`) | Không rỗng |
| `REPLY_EVENT_NAME` | env var (string) | Event server push lại để đo latency | No (default `order:status`) | Không rỗng |
| `ACK_MODE` | env var (boolean) | Có gửi kèm ack callback khi emit không | No (default `true`) | `true`/`false` |
| `MONITOR_TARGETS` | env var (string, dạng `name:pattern,name:pattern`) hoặc giữ 2 biến `DOTNET_PID_PATTERN`/`NODE_SIDECAR_PID_PATTERN` | Danh sách pattern process cần `pgrep -f` để theo dõi RAM/CPU | No (default giữ 2 pattern hiện tại cho SampleApp) | Mỗi pattern không rỗng |

### Output / Response

Giữ nguyên format report hiện có (`summary-<timestamp>.json`, `metrics-<timestamp>.csv`) — không đổi schema, để 2 file report (1 cho `SampleApp`, 1 cho `SocketIoNet.TestApp`) so sánh được trực tiếp bằng mắt.

## 8. Affected Modules

- [x] `stress-test/src/config.js` — thêm `EVENT_NAME`, `REPLY_EVENT_NAME`, `ACK_MODE`, cấu hình monitor targets linh hoạt hơn
- [x] `stress-test/src/trafficGenerator.js` — nhánh theo `ACK_MODE`
- [x] `stress-test/src/connectionPool.js` — lắng nghe `REPLY_EVENT_NAME` thay vì hard-code `order:status`
- [x] `stress-test/src/chaosScenarios.js` — dùng `EVENT_NAME` đã cấu hình, nhánh xử lý khi `ACK_MODE=false`
- [x] `stress-test/src/index.js` — wire monitor targets linh hoạt
- [x] `stress-test/.env.example` — bổ sung biến mới + ví dụ cấu hình cho `SocketIoNet.TestApp`
- [ ] `dotnet-host/SampleApp/`, `dotnet-host/SocketIoSidecar/`, `node-sidecar/` — không đổi
- [ ] `socketionet/src/SocketIoNet.Core/`, `socketionet/test/SocketIoNet.TestApp/` — không đổi (chỉ là target, theo BR-1)

## 9. Edge Cases

| Scenario | Expected Behavior |
|----------|-------------------|
| `ACK_MODE=false` nhưng chaos "abnormal payload" gửi payload khiến server không emit lại `echo-reply` | Không tính là ack-timeout (không có ack) — chỉ phát hiện qua: connection có bị disconnect bất thường sau đó, hoặc không nhận được `REPLY_EVENT_NAME` nào trong khoảng thời gian dài hợp lý (cần 1 cơ chế đếm "no-reply" riêng, không dùng chung timer với ack-timeout) |
| `socket.io-client` connect vào `SocketIoNet.TestApp` nhưng handshake không khớp hoàn toàn chuẩn EIO4 (do lib tự viết lại, có thể thiếu field nào đó) | Ghi nhận `connectError`, log rõ để developer biết là lỗi tương thích protocol, không phải lỗi tool |
| Chạy polling transport thay vì websocket (do `SocketIoNet.Core` hỗ trợ cả 2) | Không nằm trong scope — stress-test tool mặc định dùng `transports: ['websocket', 'polling']` của `socket.io-client` như hiện tại, không ép buộc transport cụ thể |
| Developer quên đổi `MONITOR_TARGETS`/pattern khi đổi target từ `SampleApp` sang `SocketIoNet.TestApp` | Pattern cũ (`node-sidecar/server.js`) sẽ không tìm thấy gì (đúng, vì không có process đó) — tool vẫn chạy tiếp, chỉ thiếu 1 cột RAM/CPU không liên quan, không crash |

## 10. Acceptance Criteria

- [ ] AC-1: `stress-test/.env` có thể cấu hình `EVENT_NAME=echo`, `REPLY_EVENT_NAME=echo-reply`, `ACK_MODE=false`, `SOCKETIO_PORT=5002` để nhắm đúng vào `SocketIoNet.TestApp` mà không cần sửa code.
- [ ] AC-2: Chạy stress-test với config trên → 100/100 connection thành công, traffic gửi `echo` liên tục, nhận lại `echo-reply`, tính được avg latency.
- [ ] AC-3: Chaos "random disconnect/reconnect" và "abnormal payload" vẫn hoạt động đúng với `EVENT_NAME=echo`, không gây crash tool dù không có ack.
- [ ] AC-4: RAM/CPU của process `SocketIoNet.TestApp` (1 process duy nhất) được sample đúng vào CSV, với pattern mới cấu hình được.
- [ ] AC-5: Chạy lại với config mặc định (không đổi gì) vẫn stress đúng `SampleApp` như trước (không breaking change).
- [ ] AC-6: Không có file nào trong `dotnet-host/`, `node-sidecar/`, `socketionet/` bị thay đổi.

## 11. Out of Scope

- Không sửa `SocketIoNet.Core`/`SocketIoNet.TestApp` để thêm ack support hoặc đổi event thành `order:create`/`order:status` (xem Open Question #1 nếu user muốn đổi hướng này).
- Không tạo report so sánh side-by-side tự động giữa 2 lần chạy (theo Assumption đã chốt ở `/ask`).
- Không chạy đồng thời cả 2 server cùng lúc.
- Không sửa/dùng `socketionet/test/SocketIoNet.StressTest` (tool stress riêng của user, viết bằng raw WebSocket) — SPEC này chỉ mở rộng tool Node.js hiện có.
- Không test transport long-polling riêng biệt (chỉ dùng default `socket.io-client` transport list).

## 12. Open Questions

| # | Question | Impact if Wrong |
|---|----------|-----------------|
| 1 | Ở `/ask`, user chọn "protocol giống hệt" để so sánh công bằng — nhưng code thực tế của `SocketIoNet.TestApp` dùng `echo`/`echo-reply` (không ack), khác hẳn `order:create`/`order:status` (có ack) của `SampleApp`. SPEC này chọn hướng: **không sửa `SocketIoNet.TestApp`**, mà làm stress-test tool linh hoạt theo protocol có sẵn của từng bên. Nếu user thực ra muốn so sánh đúng 1:1 cùng protocol có ack, cần sửa `SocketIoNet.Core`/`TestApp` thêm ack support — đây sẽ là 1 SPEC/task khác, ngoài phạm vi hiện tại. | Nếu chọn sai hướng, số liệu latency/error giữa 2 bên không so sánh được "táo với táo" hoàn toàn (khác cơ chế ack) — cần user xác nhận có chấp nhận so sánh ở mức "cùng traffic pattern, khác protocol chi tiết" hay không |
| 2 | `MONITOR_TARGETS` nên là 1 biến string dạng `name:pattern,name:pattern` (linh hoạt, nhiều process) hay giữ 2 biến cố định hiện có (`DOTNET_PID_PATTERN`, `NODE_SIDECAR_PID_PATTERN`, thêm biến thứ 3 cho trường hợp 1-process)? SPEC để PLAN phase quyết định cách implement cụ thể, miễn đạt được AC-4. | Ảnh hưởng tới độ phức tạp code, không ảnh hưởng tới business outcome |

---

**SPEC saved:** `.ai/specs/SPEC-socketionet-vs-sidecar-stress-comparison.md`

**Do you approve this SPEC?**
Reply `APPROVED` to continue to task planning.
