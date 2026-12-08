# SPEC-sidecar-reliability-and-ipc-hardening

**Status:** Draft
**Created:** 2026-12-08
**Author:** AI-assisted (ROMIO Workflow)
**Source:** Requirement Summary from /ask phase

---

## 1. Goal

Loại bỏ 2 rủi ro ổn định đã xác nhận bằng code trong kiến trúc Sidecar (`dotnet-host/SocketIoSidecar/SocketIoSidecarHost.cs` + `node-sidecar/server.js`): (1) lệnh emit/broadcast/ack bị mất lặng lẽ khi control channel đứt lúc sidecar đang restart, (2) business logic không được báo khi client cũ mất kết nối do sidecar crash. Đồng thời tạo một tài liệu khảo sát (không code) các phương án thay thế để giảm chi phí serialize 2 lần giữa Node và .NET.

## 2. Background / Context

Đây là follow-up trực tiếp của `docs/reports/REPORT-socketio-dotnet-approach-comparison.md` (mục 2.3, rủi ro #4 và #5), được viết sau khi phân tích code thực tế. Repo hiện có 2 cách triển khai Socket.IO song song để so sánh (sidecar vs lib .NET thuần); SPEC này chỉ thu hẹp vào phía sidecar, theo đúng phạm vi người dùng xác nhận ở `/ask`.

## 3. Current Behavior

- `SocketIoSidecarHost.SendAsync` (dotnet-host/SocketIoSidecar/SocketIoSidecarHost.cs:282-298): nếu `_controlClient` đang `null` (sidecar chưa kết nối lại sau crash), ném thẳng `InvalidOperationException("Sidecar control channel is not connected right now.")`. Không có hàng đợi, không có retry — lệnh bị mất nếu caller không tự bắt exception và tự lưu lại.
- `LaunchOnceAsync` (dotnet-host/SocketIoSidecar/SocketIoSidecarHost.cs:80-151): khi sidecar restart thành công, chỉ set `_controlClient` mới — không có nơi nào duyệt qua danh sách client đã kết nối trước đó để báo họ đã mất kết nối. `ClientConnected`/`ClientDisconnected` chỉ được bắn ra theo đúng message nhận được từ control channel (`DispatchControlLine`, dòng 198-256); khi sidecar restart, Node tạo `sockets` Map hoàn toàn mới (node-sidecar/server.js:51) nên không có message `disconnect` nào được gửi cho các socket cũ.
- Không có nơi nào trong `SocketIoSidecarHost` lưu lại danh sách `socketId` đang kết nối (không có registry nội bộ).

## 4. Expected Behavior

### 4.1 Outbound command queue (khắc phục rủi ro #4)

1. Khi gọi bất kỳ hàm outbound nào (`EmitToSocketAsync`, `EmitToRoomAsync`, `BroadcastAsync`, `AckAsync`, `JoinRoomAsync`, `LeaveRoomAsync`, `DisconnectClientAsync`) trong lúc `_controlClient` đang `null` (control channel đứt/đang restart), lệnh đó được đưa vào một hàng đợi nội bộ (FIFO) thay vì ném exception ngay.
2. Hàng đợi có kích thước tối đa cấu hình được (`SidecarOptions.MaxQueuedCommands`). Khi đầy, lệnh **mới nhất bị từ chối** (ném exception rõ ràng cho caller biết hàng đợi đầy — không âm thầm drop lệnh cũ, để tránh mất những lệnh đã được chấp nhận trước đó mà caller tưởng là đã gửi thành công).
3. Khi control channel kết nối lại thành công (sau khi sidecar restart xong), toàn bộ lệnh trong hàng đợi được gửi lại tự động, đúng thứ tự đã vào hàng đợi, trước khi chấp nhận lệnh mới từ caller.
4. Nếu gửi lại một lệnh trong hàng đợi thất bại (control channel lại đứt giữa chừng khi đang flush), các lệnh còn lại giữ nguyên trong hàng đợi, chờ lần kết nối lại tiếp theo.

### 4.2 Synthetic disconnect events (khắc phục rủi ro #5)

5. `SocketIoSidecarHost` tự theo dõi tập hợp `socketId` đang kết nối: thêm vào khi nhận `ClientConnected` (dispatch message `connect`), xoá khi nhận `ClientDisconnected` thật (dispatch message `disconnect`).
6. Khi phát hiện sidecar instance cũ kết thúc (process exited hoặc control channel đọc thất bại, trong `LaunchOnceAsync`) và một instance mới chuẩn bị thay thế, với **mỗi** `socketId` còn trong tập hợp đang theo dõi: bắn sự kiện `ClientDisconnected` với `Reason = "sidecar_restart"`, rồi xoá toàn bộ tập hợp (vì sidecar mới không còn biết gì về các client này).
7. Việc bắn sự kiện synthetic phải xảy ra trước khi instance mới bắt đầu nhận kết nối mới, để business logic kịp dọn state trước khi có `ClientConnected` mới (tránh race điều kiện khi 1 client thật reconnect quá nhanh).

### 4.3 Khảo sát IPC/serialize (chỉ tài liệu, không code)

8. Tạo một tài liệu khảo sát riêng (không phải phần code của SPEC này) liệt kê và đánh giá các phương án thay thế để giảm chi phí serialize 2 lần hiện tại, gồm cả:
   - Đổi encoding (vd MessagePack/Protobuf thay JSON) trên cùng kiến trúc 2 tiến trình.
   - Đổi transport (vd Unix domain socket / named pipe thay vì TCP loopback) trên cùng kiến trúc.
   - Đổi hẳn kiến trúc (vd loại bỏ hop Node, hoặc các hướng khác) — chỉ liệt kê & đánh giá ưu/nhược, không chọn thay cho người dùng.
9. Tài liệu này không bắt buộc phải thay đổi code hiện tại — là output độc lập để người dùng đọc và quyết định hướng tiếp theo.

## 5. Business Rules

- BR-1: Hàng đợi outbound chỉ tồn tại trong bộ nhớ process .NET host hiện tại — không cần persist ra đĩa/DB (đã xác nhận ở `/ask`).
- BR-2: Khi hàng đợi đầy, từ chối (throw) lệnh **mới nhất**, không drop lệnh cũ đã được chấp nhận trước đó.
- BR-3: Lệnh trong hàng đợi phải được gửi lại đúng thứ tự FIFO khi kết nối lại.
- BR-4: Synthetic disconnect phải bắn theo từng `socketId` riêng lẻ (không gộp thành 1 sự kiện duy nhất) — đúng theo lựa chọn `2A` ở `/ask`.
- BR-5: Được phép thay đổi tự do signature/API hiện có của `SocketIoSidecarHost`/`SidecarOptions`/`SidecarEvents` nếu cần (không ràng buộc tương thích ngược — xác nhận `4A` ở `/ask`).
- BR-6: Khảo sát IPC/serialize (mục 4.3) chỉ là tài liệu đánh giá, không triển khai bất kỳ thay đổi code nào cho phần này trong SPEC này.

## 6. System Flow

```
[Business logic] → gọi EmitToSocketAsync/BroadcastAsync/... trên SocketIoSidecarHost
  → nếu _controlClient != null  → gửi ngay qua control channel (như hiện tại)
  → nếu _controlClient == null  → OutboundQueue.Enqueue(command)
                                 → nếu queue đầy → throw cho caller biết

[Node sidecar crash] → LaunchOnceAsync phát hiện exit/control-channel-die
  → SocketIoSidecarHost: với mỗi socketId còn trong _knownClients
       → bắn ClientDisconnected(Reason="sidecar_restart")
  → _knownClients.Clear()
  → RunSupervisorAsync backoff & relaunch (giữ nguyên logic hiện có)

[Control channel reconnect thành công] → trước khi nhận lệnh mới
  → OutboundQueue: flush toàn bộ lệnh đang chờ theo thứ tự FIFO qua control channel mới
  → tiếp tục vòng đời bình thường (ClientConnected mới được dispatch như cũ, thêm vào _knownClients)
```

## 7. Input / Output

### Input

| Field | Type | Description | Required | Validation |
|-------|------|-------------|----------|------------|
| `SidecarOptions.MaxQueuedCommands` | int | Số lệnh outbound tối đa được giữ trong hàng đợi khi control channel đứt | Không (có default hợp lý) | Số nguyên dương |
| Các tham số hiện có của mỗi hàm outbound (`socketId`, `room`, `eventName`, `data`, `ackId`, ...) | như hiện tại | Không đổi so với API hiện tại | Như hiện tại | Như hiện tại |

### Output / Response

| Field | Type | Description |
|-------|------|-------------|
| `ClientDisconnectedEventArgs` (synthetic) | event | Giống event thật, nhưng `Reason = "sidecar_restart"` để business logic phân biệt được với disconnect thật từ client (nếu cần) |
| Exception khi hàng đợi đầy | `InvalidOperationException` (hoặc subtype mới) | Thông báo rõ: hàng đợi đã đầy, lệnh bị từ chối, không phải "control channel chưa kết nối" như message hiện tại (để phân biệt 2 tình huống khác nhau) |
| `docs/reports/REPORT-sidecar-ipc-alternatives.md` (đề xuất tên) | file Markdown | Tài liệu khảo sát các phương án thay thế serialize/IPC |

## 8. Affected Modules

- [ ] `dotnet-host/SocketIoSidecar/SocketIoSidecarHost.cs` — thêm outbound queue + synthetic disconnect logic
- [ ] `dotnet-host/SocketIoSidecar/SidecarOptions.cs` — thêm `MaxQueuedCommands`
- [ ] `dotnet-host/SocketIoSidecar/SidecarEvents.cs` — có thể cần field/giá trị mới cho `Reason` (đã có sẵn property `Reason` dạng `string?`, chỉ cần quy ước giá trị `"sidecar_restart"`, không cần đổi struct)
- [ ] Tài liệu mới: `docs/reports/REPORT-sidecar-ipc-alternatives.md` (không phải code)
- [ ] Không đụng tới: `node-sidecar/server.js`, `socketionet/`, `stress-test/`, `process-monitor/`, `dotnet-host/SampleApp`/`SampleApp2` (ngoài phạm vi)

## 9. Edge Cases

| Scenario | Expected Behavior |
|----------|-------------------|
| Hàng đợi đầy trong lúc sidecar restart kéo dài | Lệnh mới nhất bị từ chối (throw), lệnh đã trong hàng đợi vẫn giữ nguyên, log cảnh báo rõ ràng |
| Sidecar restart thất bại liên tục (hết backoff) | Hàng đợi vẫn giữ nguyên (không tự xoá), danh sách `_knownClients` đã được clear 1 lần duy nhất khi phát hiện crash đầu tiên (không lặp lại nhiều lần cho cùng 1 lần crash) |
| Control channel đứt rồi nối lại rất nhanh (dưới 1 chu kỳ) | Hàng đợi (nếu có lệnh) vẫn phải flush đúng thứ tự, không bị mất hoặc lặp lệnh |
| Một "client cũ" thực ra vẫn còn sống và cố gửi dữ liệu lên ngay sau khi synthetic disconnect đã bắn (race hiếm) | Vì Node sidecar mới hoàn toàn không biết `socketId` cũ này nữa (dòng 51 node-sidecar/server.js tạo `sockets` Map mới), control channel sẽ không bao giờ nhận lại message nào liên quan tới `socketId` cũ đó — không cần xử lý thêm, hệ quả tự nhiên của kiến trúc |
| Flush hàng đợi khi vừa kết nối lại nhưng control channel đứt ngay lập tức giữa chừng | Lệnh đang flush dở nếu gửi thất bại phải được giữ lại trong hàng đợi (không coi là đã gửi thành công), chờ lần kết nối lại tiếp theo |

## 10. Acceptance Criteria

- [ ] AC-1: Gọi `EmitToSocketAsync` trong lúc `_controlClient` là `null` (giả lập bằng cách kill node process) không còn ném exception ngay — lệnh được giữ lại, và khi sidecar restart xong, lệnh đó được gửi thực sự tới client (verify bằng cách client nhận được event).
- [ ] AC-2: Gọi outbound liên tục vượt quá `MaxQueuedCommands` trong lúc control channel đứt → các lệnh vượt ngưỡng bị từ chối bằng exception rõ ràng, các lệnh đã được chấp nhận trước đó trong hàng đợi không bị mất.
- [ ] AC-3: Khi sidecar crash trong lúc có N client đang kết nối, business logic nhận được đúng N sự kiện `ClientDisconnected` (mỗi client 1 sự kiện riêng, `Reason = "sidecar_restart"`) trước khi sidecar mới bắt đầu nhận kết nối mới.
- [ ] AC-4: Sau khi sidecar restart và các client thật tự reconnect, `ClientConnected` mới vẫn được bắn bình thường cho từng client (không bị ảnh hưởng bởi logic synthetic disconnect).
- [ ] AC-5: `docs/reports/REPORT-sidecar-ipc-alternatives.md` tồn tại, liệt kê ít nhất: (a) phương án đổi encoding, (b) phương án đổi transport, (c) ít nhất 1 phương án đổi kiến trúc khác, kèm đánh giá ưu/nhược mỗi phương án — không có code nào được thay đổi vì tài liệu này.
- [ ] AC-6: Toàn bộ test/flow hiện có của sidecar (stress-test nhắm vào `SampleApp`) vẫn chạy đúng như trước — không có regression trong flow bình thường (không crash).

## 11. Out of Scope

- Không bao gồm: sửa các rủi ro riêng của `SocketIoNet.Core` (lib .NET thuần) — đã xác nhận ở `/ask`.
- Không bao gồm: implement bất kỳ phương án thay thế IPC/serialize nào được liệt kê trong tài liệu khảo sát (mục 4.3) — chỉ khảo sát, không code.
- Không bao gồm: thay đổi giao thức giữa client thật và sidecar (Socket.IO protocol ra bên ngoài không đổi).
- Không bao gồm: persist hàng đợi outbound ra đĩa/DB (BR-1).

## 12. Open Questions

| # | Question | Impact if Wrong |
|---|----------|-----------------|
| 1 | Giá trị mặc định hợp lý cho `MaxQueuedCommands` là bao nhiêu? (ảnh hưởng tới bộ nhớ worst-case và khả năng chịu đựng thời gian restart dài) | Nếu quá nhỏ → dễ bị từ chối lệnh dù restart chỉ mất vài giây; nếu quá lớn → rủi ro tốn bộ nhớ nếu restart kéo dài bất thường. Sẽ chọn giá trị mặc định hợp lý (vd 1000) ở PLAN, có thể điều chỉnh sau. |
| 2 | Loại exception mới cho "hàng đợi đầy" nên là class riêng (`SidecarQueueFullException`) hay tái dùng `InvalidOperationException` với message khác? | Ảnh hưởng tới cách caller phân biệt 2 tình huống lỗi (chưa kết nối vs hàng đợi đầy) bằng catch-type thay vì parse message string. Sẽ quyết định ở PLAN dựa trên convention hiện có của project (hiện project không có custom exception nào khác trong `SocketIoSidecar/`). |
