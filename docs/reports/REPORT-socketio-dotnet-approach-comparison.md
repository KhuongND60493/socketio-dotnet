# Đánh giá 2 cách tái sử dụng Socket.IO trong .NET Core

**Ngày:** 2026-12-08
**Phạm vi:** So sánh (A) Node sidecar + lib wrapper .NET, và (B) lib .NET thuần tự viết trên WebSocket. Dựa trên code thực tế trong repo này: `dotnet-host/SocketIoSidecar/` + `node-sidecar/server.js` (A), và `socketionet/src/SocketIoNet.Core/` (B). Chưa đưa ra khuyến nghị cuối — đây là bản đánh giá để bạn quyết định.

---

## 1. Hai cách đang có trong repo

**(A) Sidecar:** `node-sidecar/server.js` chạy npm package `socket.io` gốc (không sửa), là tiến trình Node riêng, mở cổng Socket.IO thật cho client. `dotnet-host/SocketIoSidecar/SocketIoSidecarHost.cs` (.NET) spawn tiến trình Node đó, nói chuyện qua kênh điều khiển NDJSON-over-TCP loopback riêng (connect/disconnect/event/emit/ack/join/leave). Muốn tái sử dụng ở service khác → đóng gói `SocketIoSidecarHost` + `SidecarOptions` + `node-sidecar/` thành 1 NuGet-style lib (kèm theo thư mục Node đi cùng).

**(B) Lib thuần .NET:** `socketionet/src/SocketIoNet.Core/` tự hiện thực Engine.IO v4 + Socket.IO v4 protocol trực tiếp trên `System.Net.WebSockets` + ASP.NET Core middleware, không có tiến trình Node nào. `SampleApp2` dùng thẳng class `SocketIoServer`/`SocketIoSocket` trong cùng process.

---

## 2. Độ ổn định — retry / reconnect / error

Đây là phần quan trọng nhất theo yêu cầu, nên đi sâu từng khía cạnh.

### 2.1 Khi tiến trình/server chết giữa chừng

| | (A) Sidecar | (B) Lib .NET |
|---|---|---|
| Ai giám sát & tự restart? | `SocketIoSidecarHost.RunSupervisorAsync` — có sẵn, backoff tăng dần `1s→2s→5s→10s→30s` (`SidecarOptions.RestartBackoff`), restart tự động khi Node crash hoặc control channel chết | Không có khái niệm "restart một phần" — nếu code lib throw ra ngoài scope try/catch của 1 connection, cả tiến trình ASP.NET Core (chứa toàn bộ business logic) có nguy cơ sập theo |
| Bán kính ảnh hưởng khi crash | Chỉ mất kết nối Socket.IO, **tiến trình .NET chính (business logic) vẫn sống** — đây là lợi thế cách ly thực sự của kiến trình riêng | Lib chạy *trong* process chính — một lỗi nghiêm trọng trong phần tự viết (parser, WebSocket loop) có rủi ro cao hơn kéo theo cả service |
| Vấn đề đã phát hiện khi restart | **Chưa đồng bộ trạng thái:** khi Node sidecar crash, toàn bộ client đang nối sẽ rớt kết nối vật lý, nhưng `SocketIoSidecarHost` **không tự phát sinh sự kiện `ClientDisconnected` giả lập** cho các client đã mất — business logic phải tự lắng nghe event `Restarting` và tự dọn registry nội bộ, nếu quên sẽ có "ghost connections" treo lại trong state của app | Không áp dụng (không có khái niệm supervisor/restart riêng) |

### 2.2 Khi client rớt mạng đột ngột (rút dây, mất sóng, không đóng sạch)

Đây là tình huống thực tế hay gặp nhất với POS/thiết bị LAN không ổn định, và là nơi tôi tìm thấy khác biệt rõ rệt nhất:

- **(B) Lib .NET — có lỗ hổng thật trong code hiện tại:** `EioPacket.Open` quảng cáo `pingInterval=25000, pingTimeout=5000` cho client, nhưng **server không hề enforce timeout này**. `RunWebSocketLoop` chỉ `await _ws.ReceiveAsync(...)` vô thời hạn — nếu client biến mất mà không gửi gói Close (rút dây, crash cứng), `ReceiveAsync` sẽ treo cho tới khi hệ điều hành tự timeout TCP (có thể rất lâu, hàng phút tới hàng giờ tùy cấu hình OS), suốt thời gian đó: `SocketIoSocket` object, `WebSocket` instance, event handler list, polling queue... vẫn nằm trong `_sockets` dictionary — **leak tài nguyên thực sự cho tới khi OS phát hiện**. Cách polling (`HandlePolling`) cũng không có cơ chế evict session bỏ hoang (client polling rồi biến mất, session đó tồn tại mãi trong `_sockets`).
- **(A) Sidecar:** dùng nguyên `socket.io`/`engine.io` gốc của Node — thư viện gốc đã có cơ chế ping-timeout trưởng thành, tự đóng + dọn session khi client im lặng quá `pingTimeout`. Đây là chỗ (A) ăn điểm rõ ràng vì kế thừa code đã được cộng đồng kiểm chứng hàng năm trời, thay vì tự viết lại từ đầu.

→ Đây **không phải lý thuyết** — ngay trong session làm việc này, lib (B) đã có 2 lỗi thực tế bị phát hiện: (1) thiếu ack support (đã vá), (2) đọc 1 frame WebSocket rồi coi là trọn message (`RunWebSocketLoop` không loop theo `r.EndOfMessage`) — với message bị fragment qua nhiều frame hoặc > 64KB sẽ bị cắt cụt/parse lỗi (test stress đã thấy "Event parse error" khi gửi payload lớn). Mỗi lỗi kiểu này là một rủi ro ổn định phải tự tìm tự vá, trong khi (A) dựa vào code đã được hardening sẵn.

### 2.3 Khi kênh điều khiển (control channel) của sidecar gián đoạn (riêng cho A)

- `SendAsync` trong `SocketIoSidecarHost` sẽ **throw `InvalidOperationException`** nếu `_controlClient` đang null (đang restart) — nghĩa là **mọi `EmitToSocketAsync`/`BroadcastAsync` gọi đúng lúc sidecar đang restart sẽ bị mất, không có hàng đợi/retry nội bộ**. Business logic phía trên bắt buộc phải tự try/catch + tự quyết định retry hay bỏ qua. Đây là một rủi ro cần lưu ý nếu đóng gói thành lib dùng chung — nên cân nhắc thêm outbound queue có giới hạn khi chuẩn hoá lại.
- Ack timeout phía Node (`ACK_TIMEOUT_MS`, mặc định 15s) đã tự trả lỗi `ack_timeout` về client thay vì treo mãi — điểm cộng, tránh client bị treo khi .NET không trả lời ack kịp.

### 2.4 Retry/reconnect từ phía client (trình duyệt/app dùng socket.io-client)

Không khác biệt — cả hai đều implement đúng Engine.IO/Socket.IO v4 ở tầng giao thức (handshake OPEN/CONNECT giống nhau), nên cơ chế tự reconnect có sẵn trong `socket.io-client` (exponential backoff mặc định của client SDK) hoạt động như nhau với cả 2 server. Khác biệt chỉ nằm ở việc **server có giữ được session/sid cũ hay không** khi client reconnect — cả 2 cách hiện tại đều cấp `sid` mới hoàn toàn khi client tạo kết nối Engine.IO mới (không có cơ chế resume theo id cũ ở tầng business), nên ngang nhau ở điểm này.

**Tóm lại mục ổn định:** (A) có bán kính nổ nhỏ hơn khi crash + hưởng lợi từ 1 thư viện Node đã trưởng thành (ping-timeout, chống treo), nhưng có risk "mất event lặng lẽ" khi control channel đứt và "ghost connection" nếu quên dọn registry sau crash. (B) rủi ro tập trung ở chỗ: tự viết protocol từ đầu nên còn thiếu nhiều cơ chế phòng thủ (ping-timeout thật, multi-frame reassembly, idle-session eviction) — những cái socket.io/engine.io gốc đã làm sẵn.

---

## 3. Giải phóng & tận dụng resource

| | (A) Sidecar | (B) Lib .NET |
|---|---|---|
| Số tiến trình | 2 (Node + .NET) | 1 (.NET) |
| Dọn dẹp khi dừng | `DisposeAsync`/`StopAsync` gửi SIGTERM trước, chờ 2s, kill cứng cả process tree nếu cần (`TrySendSigTerm`/`TryKill(entireProcessTree:true)`) — khá chỉn chu | Chỉ còn lại object .NET bình thường theo GC; `_ws?.Dispose()` có gọi trong `finally` của `RunWebSocketLoop`, ổn cho trường hợp thoát sạch, nhưng **không có nơi nào dọn `_sockets` entry khi session treo do mất ping-timeout** (xem mục 2.2) |
| Chi phí IPC | Có — mỗi event phải serialize 2 lần (socket.io packet → JSON NDJSON → .NET object) và đi qua TCP loopback, tăng thêm 1 network hop + 1 lần parse JSON so với (B) | Không có hop trung gian — business logic nhận thẳng `JsonElement[]` từ packet gốc, ít CPU hơn cho mỗi message |
| Baseline memory (quan sát thực tế từ Task Manager bạn gửi) | `SampleApp` + Node runtime con: **~24.2 MB tổng** (Node ~18.2MB + C# host ~6.0MB) | `SampleApp2` (SocketIoNet.Core, cùng lúc, cùng máy): **~235.2 MB** |
| CPU khi idle | 0% cả hai (quan sát cùng thời điểm) | 0% |

Lưu ý quan trọng về con số memory: đây là **1 điểm dữ liệu lúc gần như idle**, không phải benchmark dưới tải — chênh lệch ~10 lần là bất thường và đáng chú ý, nhưng cần `process-monitor` (vừa build xong) chạy cùng `stress-test` để xác nhận đây có phải xu hướng ổn định dưới tải hay chỉ là chi phí khởi động một lần (JIT warm-up của ASP.NET Core, buffer pool cấp phát sẵn...). **Khuyến nghị: chạy lại bộ đo trước khi kết luận bằng con số này.**

Về *tận dụng* resource (throughput/latency dưới tải) — cùng lý do, tôi chưa có số liệu stress-test thật cho cả 2 (phần `ACK_MODE`/`EVENT_NAME` của `stress-test/` đã sẵn sàng target cả `SampleApp` và `SampleApp2` cùng protocol `order:create`/`order:status`), nên phần này nên đo bằng công cụ sẵn có trước khi đưa con số định lượng vào bản đánh giá.

---

## 4. Các tiêu chí khác

| Tiêu chí | (A) Sidecar | (B) Lib .NET |
|---|---|---|
| Độ hoàn thiện giao thức | Đầy đủ (bản gốc): namespace, room, binary attachment, adapter mở rộng (Redis adapter để scale nhiều instance), middleware auth... | Thiếu nhiều: chỉ namespace mặc định `/`, không thấy room/broadcast theo room ở tầng packet thật (chỉ `Broadcast` lặp qua toàn bộ socket), không có binary payload, không có adapter để scale ngang nhiều instance |
| Tương thích client SDK | 100% — vì dùng đúng engine gốc | Rủi ro tương thích về lâu dài — mỗi lần client SDK nâng cấp version giao thức, phải tự cập nhật lại protocol tay |
| Độ trưởng thành / được kiểm chứng | Cao — `socket.io` là lib được dùng rộng rãi, đã qua nhiều năm vá lỗi cộng đồng | Thấp — code tự viết, mới, đã phát hiện 2 bug nghiêm trọng về protocol ngay trong quá trình làm việc này; nên giả định còn bug ẩn tương tự (edge case EIO v4 khác) |
| Triển khai/vận hành | Phức tạp hơn: cần cài thêm Node runtime trên máy chạy, quản lý thêm 1 tiến trình (log riêng, theo dõi riêng), container phải có 2 runtime | Đơn giản hơn: chỉ 1 runtime .NET, 1 tiến trình, dễ đóng gói/deploy |
| Độ trễ mỗi message | Cao hơn 1 chút do thêm 1 hop IPC + serialize JSON 2 lần | Thấp hơn — xử lý trực tiếp trong cùng process |
| Công sức bảo trì lib dùng chung | Phải đóng gói kèm cả thư mục Node + script, version hóa cả 2 phía (Node package.json lẫn .NET nuget) — phức tạp hơn khi publish 1 lib để tái sử dụng nhiều service | Chỉ là 1 .NET assembly thuần, dễ đóng gói NuGet, dễ version, dễ tái sử dụng |
| Rủi ro tương lai | Thấp dần theo thời gian (lib nền tảng ổn định) | Cao hơn — mỗi tính năng mới (binary, room thật, namespace, scale-out adapter, idle-timeout...) đều phải tự code và tự test lại từ đầu |

---

## 5. Tóm tắt rủi ro đã xác nhận bằng code (không phải suy đoán)

1. **(B)** Không enforce `pingTimeout` phía server dù đã quảng cáo giá trị cho client → treo connection + leak resource khi client rớt mạng đột ngột, không đóng sạch.
2. **(B)** `RunWebSocketLoop` đọc 1 frame rồi xử lý ngay, không loop theo `r.EndOfMessage` → message bị fragment hoặc lớn có thể bị xử lý sai/lỗi parse (đã quan sát được qua chaos-test payload lớn).
3. **(B)** Không có cơ chế evict session polling bị bỏ hoang → có thể tích luỹ rác trong `_sockets` dictionary theo thời gian.
4. **(A)** `SendAsync` ném exception và **không queue/retry** khi control channel đang đứt (trong lúc sidecar restart) → event bị mất lặng lẽ nếu business logic không tự xử lý.
5. **(A)** Không tự phát sự kiện disconnect giả lập cho các client cũ khi sidecar restart → business logic phải tự dọn state, dễ quên dẫn tới "ghost connection" trong application state (không phải ở tầng OS/process).

---

## 6. Câu hỏi còn mở (cần bạn quyết định trước khi chọn hướng)

- Mục tiêu dài hạn có cần room/namespace/binary/scale nhiều instance (Redis adapter) không? Nếu có → (B) hiện thiếu rất nhiều, phải tự xây tiếp, công sức không nhỏ.
- Có chấp nhận thêm Node.js runtime vào môi trường triển khai không (một số nơi chỉ muốn 1 runtime .NET thuần)?
- Mức độ chấp nhận rủi ro với 1 giao thức tự viết (B) — có đội ngũ đủ để maintain/test kỹ protocol edge case lâu dài không, hay ưu tiên dựa vào lib gốc đã kiểm chứng (A)?
- Có cần chạy benchmark tải thật (dùng `stress-test/` + `process-monitor/` đã build) trước khi chốt, để thay các quan sát "1 điểm dữ liệu" ở mục 3 bằng số liệu dưới tải thật không?

Tôi chưa đưa khuyến nghị cuối cùng — đây là bản đánh giá khách quan theo đúng yêu cầu "cho tôi 1 bản đánh giá trước". Khi bạn sẵn sàng, tôi có thể chạy benchmark thật (stress-test + process-monitor song song cả 2 app) để thay các con số ước lượng ở mục 3 bằng dữ liệu đo được, hoặc đi tiếp vào một hướng cụ thể bạn chọn.
