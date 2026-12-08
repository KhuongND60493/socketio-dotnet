# SPEC-sampleapp2-socketionet-with-ack

**Status:** Draft
**Created:** 2026-12-08
**Author:** AI-assisted (ROMIO Workflow)
**Source:** Requirement Summary from /ask phase

---

## 1. Goal

Thêm ack support vào lib `SocketIoNet.Core`, và tạo project mới `dotnet-host/SampleApp2` dùng lib này để host một Socket.IO server implement **đúng cùng protocol** với `SampleApp` (`order:create` có ack → `order:status`), để stress-test tool so sánh công bằng 1:1 giữa 2 cách triển khai (`node-sidecar` gốc vs `SocketIoNet.Core` tự viết).

## 2. Background / Context

Ở SPEC trước (`SPEC-socketionet-vs-sidecar-stress-comparison`), đã xác nhận `SocketIoNet.Core` chưa hỗ trợ ack, nên phải dùng event `echo`/`echo-reply` (không ack) của `SocketIoNet.TestApp` có sẵn để so sánh — chấp nhận so sánh không hoàn toàn 1:1. User giờ xác nhận muốn so sánh đúng 1:1, chấp nhận việc phải sửa `SocketIoNet.Core` để thêm ack.

**Đã đọc kỹ code để xác định đúng việc cần làm:**
- `socketionet/src/SocketIoNet.Core/Packets.cs`: `SioPacket.Ack(int id, object[] payload)` → `"43" + id + JsonSerializer.Serialize(payload)` — **helper tạo ack packet đã có sẵn, nhưng chưa được dùng ở đâu cả**.
- `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs`:
  - `On(string eventName, Action<JsonElement[]> handler)` — handler hiện tại **không có cách nào gọi ack về client** (không nhận ack callback).
  - `ProcessMessage(string msg)`: khi `msg.StartsWith("42")` (Socket.IO EVENT packet), code hiện tại làm `var json = msg[2..]` — **giả định không có ackId nào** giữa `"42"` và phần JSON. Theo chuẩn Socket.IO v4, khi client emit kèm ack callback (như `socket.io-client` vẫn làm ở `stress-test/` khi `ACK_MODE=true`), packet thực tế là `"42" + <ackId số nguyên> + <JSON array>` (ví dụ `"421[\"order:create\",{...}]"`, ackId=1). Code hiện tại sẽ **parse sai/throw** khi gặp packet có ackId, vì cố `JsonSerializer.Deserialize<JsonElement[]>` trên chuỗi bắt đầu bằng số thay vì `[`.
- `socketionet/test/SocketIoNet.TestApp/Program.cs`: dùng `socket.On("echo", args => {...})` — chữ ký đơn giản, không cần ack. **Phải giữ nguyên hoạt động được sau khi sửa lib** (không breaking change).

## 3. Current Behavior

- `SocketIoNet.Core` chỉ hỗ trợ emit/on theo kiểu "fire-and-forget" (push), không có khái niệm ack.
- Gửi packet có ackId vào `SocketIoNet.TestApp` hiện tại (ví dụ nếu stress-test tool gọi với `ACK_MODE=true` vào port 5002) sẽ bị lỗi parse ở `ProcessMessage` (ném exception, bị catch và log `Event parse error`, event không được xử lý).
- Không có project `SampleApp2` nào tồn tại.

## 4. Expected Behavior

1. **`SocketIoNet.Core` — thêm ack support:**
   - `ProcessMessage` phải nhận diện đúng packet dạng `"42" + <ackId optional, chỉ gồm chữ số> + <JSON array>`, tách riêng `ackId` (nếu có) và phần JSON, trước khi deserialize.
   - Khi có `ackId`, handler của event đó phải được gọi kèm theo một cách để "trả ack" — khi gọi, server phải gửi packet `SioPacket.Ack(ackId, data)` (đã có helper) về đúng client đó.
   - Khi không có `ackId` (client emit không kèm callback, như `echo` hiện tại), hành vi phải giữ nguyên y như cũ — không ack nào được gửi, không lỗi xảy ra.
   - API hiện có `On(string eventName, Action<JsonElement[]> handler)` phải **tiếp tục hoạt động không đổi** (để không breaking `SocketIoNet.TestApp`) — ack chỉ là khả năng **thêm vào**, qua một overload/cơ chế mới, không bắt buộc dùng.
2. **Project mới `dotnet-host/SampleApp2/`:**
   - Reference `socketionet/src/SocketIoNet.Core/SocketIoNet.Core.csproj` (tương tự cách `SocketIoNet.TestApp` đang reference, chỉ đổi relative path phù hợp vị trí mới).
   - Implement đúng event `order:create`: nhận request kèm ack, trả ack với nội dung tương đương `SampleApp` (`{status:"accepted"}`), rồi emit `order:status` (`{status:"cooking"}`) về lại đúng client đó — mirror logic của `dotnet-host/SampleApp/Program.cs`.
   - Lắng nghe ở port `5002` (cùng port với `SocketIoNet.TestApp` — 2 app này không chạy đồng thời, theo Business Rule đã chốt).
   - Có endpoint `/health` tương tự `SocketIoNet.TestApp` (tối thiểu: trạng thái sống, số connection, số message) — hữu ích để verify trước khi stress, giữ nhất quán với `TestApp` đã có.
3. Stress-test tool (`stress-test/`, đã hỗ trợ `EVENT_NAME`/`REPLY_EVENT_NAME`/`ACK_MODE` từ SPEC trước) chạy với `SOCKETIO_PORT=5002`, `EVENT_NAME=order:create`, `REPLY_EVENT_NAME=order:status`, `ACK_MODE=true` → so sánh đúng 1:1 với kết quả đã có của `SampleApp` (không cần sửa gì thêm ở `stress-test/`).

## 5. Business Rules

- BR-1: Thay đổi ở `SocketIoNet.Core` phải **backward-compatible** — `SocketIoNet.TestApp` (dùng `echo`/`echo-reply`, không ack) phải tiếp tục build và chạy đúng như cũ, không cần sửa file nào trong `SocketIoNet.TestApp/`.
- BR-2: `SampleApp2` đặt tại `dotnet-host/SampleApp2/`, cùng cấp với `dotnet-host/SampleApp/`.
- BR-3: `SampleApp2` lắng nghe port `5002`, không chạy đồng thời với `SocketIoNet.TestApp` (cùng port).
- BR-4: Không sửa `dotnet-host/SampleApp/`, `dotnet-host/SocketIoSidecar/`, `node-sidecar/`.
- BR-5: Không sửa `stress-test/` thêm — cấu hình `EVENT_NAME`/`REPLY_EVENT_NAME`/`ACK_MODE`/`MONITOR_TARGETS` đã đủ dùng từ SPEC trước.
- BR-6: Ack packet trả về phải đúng format Socket.IO v4 chuẩn (`"43" + ackId + JSON`) để `socket.io-client` (dùng trong `stress-test/`) nhận diện đúng là ack, không phải event thường.

## 6. System Flow

```
[stress-test client (socket.io-client, ACK_MODE=true)]
  → emit "order:create" kèm ackId (packet "42<ackId>[...]")
  → [SocketIoNet.Core: SocketIoSocket.ProcessMessage]
      → tách ackId + JSON
      → gọi handler đã đăng ký cho "order:create", kèm ack callback
  → [SampleApp2/Program.cs handler]
      → gọi ack callback → trả {status:"accepted"}
      → [SocketIoSocket gửi packet "43<ackId>[{status:"accepted"}]"]
      → socket.Emit("order:status", {status:"cooking"})
      → [SocketIoSocket gửi packet "42[\"order:status\",{status:"cooking"}]"]
  → [stress-test client] nhận ack (latency ack) + nhận "order:status" (latency round-trip)
```

## 7. Input / Output

### Input

| Field | Type | Description | Required | Validation |
|-------|------|-------------|----------|------------|
| Socket.IO packet `42<ackId>[eventName, data]` | wire protocol | Client emit kèm ack | Required khi `ACK_MODE=true` ở stress-test | `ackId` chỉ gồm chữ số, liền sau `"42"`, trước `[` |
| `eventName = "order:create"` | string | Event mà `SampleApp2` lắng nghe | Required | Đúng tên, phân biệt hoa/thường |

### Output / Response

| Field | Type | Description |
|-------|------|-------------|
| Packet `43<ackId>[{status:"accepted"}]` | wire protocol | Ack trả về đúng client đã emit |
| Packet `42["order:status",{status:"cooking"}]` | wire protocol | Event push tiếp theo, cùng client |
| `GET /health` | JSON | `{status, uptime, connected, messages, clients}` — tối thiểu, giống `SocketIoNet.TestApp` |

## 8. Affected Modules

- [x] `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs` — thêm ack support (parse ackId, cơ chế gọi ack, overload mới cho `On` hoặc tham số ack trong handler hiện có)
- [ ] `socketionet/src/SocketIoNet.Core/Packets.cs` — không cần đổi (`SioPacket.Ack` đã có sẵn, đúng format cần dùng)
- [x] **Mới:** `dotnet-host/SampleApp2/` (csproj + Program.cs, reference `SocketIoNet.Core`)
- [ ] `socketionet/test/SocketIoNet.TestApp/` — không đổi (chỉ cần vẫn build/chạy đúng sau khi sửa lib — xem BR-1)
- [ ] `dotnet-host/SampleApp/`, `dotnet-host/SocketIoSidecar/`, `node-sidecar/`, `stress-test/` — không đổi

## 9. Edge Cases

| Scenario | Expected Behavior |
|----------|-------------------|
| Client emit `order:create` **không** kèm ack (ví dụ test thủ công, hoặc stress-test chạy với `ACK_MODE=false`) | Server vẫn xử lý event bình thường (emit `order:status`), chỉ không có ack nào được gửi — không lỗi, không treo |
| Nhiều client emit đồng thời, mỗi client có `ackId` riêng (do `socket.io-client` tự tăng id theo từng client, không global) | Ack phải được gửi đúng về client đã emit, không gửi nhầm/broadcast — xác nhận lại cách `ProcessMessage` hiện tại đã gắn đúng theo từng `SocketIoSocket` instance (mỗi client 1 instance riêng, không có vấn đề nhầm lẫn) |
| `ackId` xuất hiện nhưng không có handler nào đăng ký cho event đó | Không gửi ack (giống hành vi hiện tại khi không tìm thấy handler — event bị bỏ qua, chỉ khác là cũng không có ack) |
| `SocketIoNet.TestApp` (đang dùng `echo`, không ack) chạy lại sau khi sửa `SocketIoNet.Core` | Phải hoạt động y nguyên — đây là tiêu chí bắt buộc (BR-1), cần test lại bằng `SocketIoNet.StressTest` có sẵn hoặc chạy lại `stress-test/` với `ACK_MODE=false` như đã verify ở task trước |

## 10. Acceptance Criteria

- [ ] AC-1: `SocketIoNet.Core` build thành công, `SocketIoNet.TestApp` vẫn build và chạy đúng như cũ (xác nhận lại bằng cách chạy `echo`/`echo-reply` qua `stress-test/` với `ACK_MODE=false` — kết quả tương đương lần test trước).
- [ ] AC-2: `dotnet-host/SampleApp2` build thành công, chạy ở port 5002, có `/health`.
- [ ] AC-3: Chạy `stress-test/` với `SOCKETIO_PORT=5002`, `EVENT_NAME=order:create`, `REPLY_EVENT_NAME=order:status`, `ACK_MODE=true`, `MONITOR_TARGETS=dotnet:SampleApp2/bin` → 100/100 connections, ack nhận được đúng (`totalAckReceived` ≈ `totalSent`), `order:status` nhận được đúng, không có `timeout` giả do lỗi parse packet.
- [ ] AC-4: So sánh được trực tiếp file report của `SampleApp2` với report đã có của `SampleApp` (cùng field, cùng protocol) — không cần chỉnh sửa gì thêm ở `stress-test/`.
- [ ] AC-5: Không có file nào trong `dotnet-host/SampleApp/`, `dotnet-host/SocketIoSidecar/`, `node-sidecar/`, `socketionet/test/SocketIoNet.TestApp/`, `stress-test/` bị thay đổi.

## 11. Out of Scope

- Không sửa `SocketIoNet.TestApp` để dùng ack — giữ nguyên `echo`/`echo-reply`.
- Không chạy `SampleApp2` và `SocketIoNet.TestApp` đồng thời.
- Không implement ack cho transport long-polling nếu phát sinh phức tạp riêng biệt (ack qua WebSocket là đủ cho mục tiêu so sánh — polling đã ít dùng trong test hiện tại vì `socket.io-client` ưu tiên websocket).
- Không viết report so sánh tự động.
- Không sửa `stress-test/` (đã đủ dùng từ SPEC trước).

## 12. Open Questions

| # | Question | Impact if Wrong |
|---|----------|-----------------|
| 1 | API thêm ack vào `SocketIoSocket.On` nên là overload mới (ví dụ `On(string, Action<JsonElement[], AckCallback?>)`) giữ nguyên overload cũ, hay đổi tham số của overload cũ thành optional? SPEC để PLAN phase quyết định implementation cụ thể, miễn giữ đúng BR-1 (không breaking `TestApp`). | Ảnh hưởng độ sạch của API, không ảnh hưởng business outcome |
| 2 | `SampleApp2` có cần `Properties/launchSettings.json` giống `SampleApp` để chạy qua Rider không, hay chỉ cần `dotnet run`/`dotnet bin/.../SampleApp2.dll` là đủ cho mục đích stress-test? | Nếu cần Rider, PLAN phase thêm bước tạo launchSettings tương tự task trước đã làm cho `SampleApp` |

---

**SPEC saved:** `.ai/specs/SPEC-sampleapp2-socketionet-with-ack.md`

**Do you approve this SPEC?**
Reply `APPROVED` to continue to task planning.
