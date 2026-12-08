# PLAN-sampleapp2-socketionet-with-ack

**Status:** Draft
**Created:** 2026-12-08
**Source:** SPEC-sampleapp2-socketionet-with-ack.md (APPROVED)

---

## 1. Scope

(a) Thêm ack support vào `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs`, backward-compatible với `SocketIoNet.TestApp`. (b) Tạo `dotnet-host/SampleApp2/` (csproj + Program.cs + launchSettings.json), implement `order:create`(ack)/`order:status`, port 5002. Không sửa `SampleApp`, `SocketIoSidecar`, `node-sidecar`, `stress-test/`, `SocketIoNet.TestApp`.

Resolve Open Questions từ SPEC:
- **OQ-1 (API shape):** Thêm overload mới `On(string, Action<JsonElement[], AckCallback?>)` với `public delegate Task AckCallback(params object[] data);`. Overload cũ `On(string, Action<JsonElement[]>)` giữ nguyên chữ ký, implement bằng cách wrap vào overload mới (`(data, ack) => oldHandler(data)`) — không đổi public API cũ, 100% backward-compatible.
- **OQ-2 (launchSettings):** Có — tạo `dotnet-host/SampleApp2/Properties/launchSettings.json` tương tự `SocketIoNet.TestApp`, để chạy được qua Rider giống các app khác trong repo, nhất quán với cách đã làm cho `SampleApp` ở task trước.

## 2. Files Inspected

- `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs` — cấu trúc `_eventHandlers: ConcurrentDictionary<string, List<Action<JsonElement[]>>>`; `ProcessMessage` xử lý `msg.StartsWith("42")` bằng `json = msg[2..]` (không parse ackId); `Send(string pkt)` đã có sẵn, dùng lại được để gửi ack packet.
- `socketionet/src/SocketIoNet.Core/Packets.cs` — `SioPacket.Ack(int id, object[] payload) => "43" + id + JsonSerializer.Serialize(payload)` — dùng trực tiếp, không cần đổi.
- `socketionet/test/SocketIoNet.TestApp/Program.cs` — dùng đúng `socket.On("echo", args => {...})` (overload cũ) và `socket.On("broadcast", args => {...})` — xác nhận chỉ cần giữ nguyên overload cũ hoạt động y nguyên.
- `socketionet/test/SocketIoNet.TestApp/SocketIoNet.TestApp.csproj` — `Sdk="Microsoft.NET.Sdk.Web"`, `TargetFramework=net6.0`, reference `SocketIoNet.Core` qua `..\..\src\SocketIoNet.Core\SocketIoNet.Core.csproj`, có `PackageReference Swashbuckle.AspNetCore` (Swagger — không cần cho `SampleApp2`, không bắt buộc copy).
- `socketionet/test/SocketIoNet.TestApp/Properties/launchSettings.json` — có `iisSettings` + 2 profile (`SocketIoNet.TestApp`, `IIS Express`) — chỉ cần profile `Project` đơn giản cho `SampleApp2`, không cần IIS Express (không dùng).
- `dotnet-host/SampleApp/Program.cs` — logic cần mirror: nhận `order:create`, ack `{status:"accepted"}`, emit `order:status` `{status:"cooking"}`.

## 3. Files Expected To Change

**Sửa (backward-compatible, có kiểm tra lại):**
- `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs`

**Mới:**
- `dotnet-host/SampleApp2/SampleApp2.csproj`
- `dotnet-host/SampleApp2/Program.cs`
- `dotnet-host/SampleApp2/Properties/launchSettings.json`

Không file nào khác bị đổi (đúng AC-5: `SampleApp`, `SocketIoSidecar`, `node-sidecar`, `SocketIoNet.TestApp`, `stress-test/` giữ nguyên).

## 4. Current Architecture Understanding

`SocketIoNet.Core` là lib tầng thấp, tự quản lý parsing Engine.IO/Socket.IO packet thủ công (không dùng thư viện socket.io nào). `SocketIoSocket` là nơi duy nhất cần sửa để thêm ack — mọi logic parse/gửi packet đều tập trung ở đây (`ProcessMessage`, `Send`). `SocketIoServer`/`Packets.cs` không cần đổi.

`SampleApp2` sẽ có cấu trúc giống `SocketIoNet.TestApp` (ASP.NET Core minimal hosting + `SocketIoServer` tự tạo, không qua DI container phức tạp) hơn là giống `SampleApp` (console `Exe` + `SocketIoSidecarHost`) — vì dùng `SocketIoNet.Core` nghĩa là chạy trực tiếp trong process ASP.NET Core, không spawn process con nào (giống nhận định ở PLAN trước).

## 5. Design Approach

**`SocketIoSocket.cs` — ack support:**

1. Thêm `public delegate Task AckCallback(params object[] data);` ở đầu file (hoặc trong `SocketIoSocket` class).
2. Đổi kiểu lưu trữ handler nội bộ: `_eventHandlers: ConcurrentDictionary<string, List<Action<JsonElement[], AckCallback?>>>`.
3. Thêm overload mới `On(string eventName, Action<JsonElement[], AckCallback?> handler)` — đăng ký trực tiếp vào `_eventHandlers`.
4. Sửa overload cũ `On(string eventName, Action<JsonElement[]> handler)` — implement bằng cách gọi overload mới: `return On(eventName, (data, _) => handler(data));` — giữ đúng signature cũ, không breaking.
5. Sửa `ProcessMessage`: khi `msg.StartsWith("42")`:
   - Sau `"42"`, dùng loop/`TakeWhile(char.IsDigit)` để tách phần số (ackId) khỏi phần còn lại (JSON array, luôn bắt đầu bằng `[`).
   - Nếu có số → `int ackId = int.Parse(...)`; tạo `AckCallback ackCallback = data => Send(SioPacket.Ack(ackId, data));`.
   - Nếu không có số → `AckCallback? ackCallback = null;`.
   - Gọi từng handler: `h(evData, ackCallback)` thay vì `h(evData)`.
6. Không đổi `Emit`/`Broadcast`/`On Disconnect`/transport logic khác.

**`dotnet-host/SampleApp2/`:**

- `.csproj`: `Sdk="Microsoft.NET.Sdk.Web"`, `TargetFramework=net6.0` (khớp với `SocketIoNet.Core`/`TestApp`, tránh rủi ro cross-targeting không cần thiết), `ProjectReference` tới `..\..\socketionet\src\SocketIoNet.Core\SocketIoNet.Core.csproj`. Không cần `Swashbuckle` (không dùng Swagger).
- `Program.cs`: mirror cấu trúc `SocketIoNet.TestApp/Program.cs`, nhưng:
  - `socket.On("order:create", (args, ack) => { ... })` — dùng overload mới có ack.
  - Trong handler: nếu `ack != null`, gọi `_ = ack(new { status = "accepted" })` (fire-and-forget, nhất quán với cách `TestApp` đang gọi `Emit` không await).
  - Sau đó `_ = socket.Emit("order:status", new { status = "cooking" })`.
  - Giữ `OnDisconnect` + counter `connected`/`messages` + endpoint `/health` giống `TestApp` (đổi `status` text log thành "SampleApp2 (SocketIoNet)" cho rõ nguồn).
  - `app.Run("http://0.0.0.0:5002")` — giữ đúng port đã chốt (BR-3).
- `Properties/launchSettings.json`: 1 profile `"SampleApp2"`, `commandName: "Project"`, `environmentVariables: { ASPNETCORE_ENVIRONMENT: "Development" }` — không cần `iisSettings`/`IIS Express` (không dùng, khác với template mặc định của `TestApp`).

## 6. Step-by-step Implementation

1. Sửa `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs` theo Design Approach (delegate, đổi kiểu `_eventHandlers`, 2 overload `On`, sửa `ProcessMessage`).
2. Build lại `SocketIoNet.sln` toàn bộ (`dotnet build`) — xác nhận `SocketIoNet.Core` và `SocketIoNet.TestApp` vẫn build sạch (không lỗi do đổi kiểu dữ liệu nội bộ).
3. Tạo `dotnet-host/SampleApp2/SampleApp2.csproj`.
4. Tạo `dotnet-host/SampleApp2/Program.cs`.
5. Tạo `dotnet-host/SampleApp2/Properties/launchSettings.json`.
6. Build `dotnet-host/SampleApp2` — xác nhận build sạch, reference đúng `SocketIoNet.Core`.
7. Chạy `SocketIoNet.TestApp` (port 5002) → chạy `stress-test/` với `ACK_MODE=false`, `EVENT_NAME=echo`, `REPLY_EVENT_NAME=echo-reply` (y như cấu hình đã verify ở task trước) → xác nhận kết quả tương đương (AC-1, regression check cho BR-1).
8. Dừng `TestApp`, chạy `SampleApp2` (cùng port 5002) → chạy `stress-test/` với `ACK_MODE=true`, `EVENT_NAME=order:create`, `REPLY_EVENT_NAME=order:status`, `MONITOR_TARGETS=dotnet:SampleApp2/bin` → xác nhận 100/100 connect, ack nhận đúng, `order:status` nhận đúng (AC-2, AC-3).
9. So sánh thủ công file summary JSON của `SampleApp2` với file summary JSON đã có của `SampleApp` (AC-4).

## 7. Data Model Changes

Không có.

## 8. API Changes

- **API mới (additive, không breaking) trong `SocketIoNet.Core`:** delegate `AckCallback`, overload `SocketIoSocket.On(string, Action<JsonElement[], AckCallback?>)`.
- Không có API HTTP mới ngoài `/health` của `SampleApp2` (đã có cùng dạng ở `TestApp`).

## 9. Config Changes

- `dotnet-host/SampleApp2/Properties/launchSettings.json` — file mới, không ảnh hưởng config nào khác.

## 10. Test Plan

1. **Regression `SocketIoNet.TestApp` (AC-1, BR-1):** sau khi sửa `SocketIoSocket.cs`, build lại `SocketIoNet.sln`, chạy `TestApp`, chạy `stress-test/` với config `echo`/`echo-reply`/`ACK_MODE=false` như đã làm ở task trước — so kết quả (100/100 connect, sent≈statusReceived, 0 ack giả).
2. **`SampleApp2` end-to-end (AC-2, AC-3):** build + chạy `SampleApp2`, verify `/health`; chạy `stress-test/` với `order:create`/`order:status`/`ACK_MODE=true` — xác nhận `totalAckReceived` ≈ `totalSent` (ack hoạt động đúng), `totalStatusReceived` ≈ `totalSent` (push cũng đúng), không có packet-parse error trong log `SampleApp2`.
3. **So sánh (AC-4):** đối chiếu 2 file JSON summary (`SampleApp` cũ đã có, `SampleApp2` mới) — cùng field, đọc được trực tiếp.
4. **No side effects (AC-5):** kiểm tra chỉ `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs` (sửa) + 3 file mới trong `dotnet-host/SampleApp2/` bị đổi.

## 11. Risks

- **Trung bình:** Parse ackId bằng cách tách chữ số ở đầu chuỗi sau `"42"` có thể nhạy cảm nếu `JsonSerializer` tương lai thêm whitespace hoặc format khác — hiện tại `socket.io-client`/chuẩn Socket.IO v4 không chèn khoảng trắng giữa ackId và JSON nên rủi ro thấp trong phạm vi test này.
- **Thấp:** Đổi kiểu `_eventHandlers` là thay đổi nội bộ (private field), không ảnh hưởng gì tới consumer ngoài nếu 2 overload `On` giữ đúng hành vi — rủi ro chủ yếu nằm ở lỗi coding, sẽ bắt được ngay ở bước build + regression test.

## 12. Rollback Plan

- Revert `socketionet/src/SocketIoNet.Core/SocketIoSocket.cs` về bản trước (chỉ 1 file, dễ revert).
- Xóa `dotnet-host/SampleApp2/` hoàn toàn — không ảnh hưởng gì khác.

---

**PLAN saved:** `.ai/plans/PLAN-sampleapp2-socketionet-with-ack.md`

**Do you approve this PLAN?**
Reply `APPROVED CODE` to proceed to implementation.
