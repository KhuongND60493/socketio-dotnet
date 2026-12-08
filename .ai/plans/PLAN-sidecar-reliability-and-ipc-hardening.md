# PLAN-sidecar-reliability-and-ipc-hardening

> SPEC: `.ai/specs/SPEC-sidecar-reliability-and-ipc-hardening.md`
> Date: 2026-12-08

---

## 1. Files thay đổi

| File | Action | Ghi chú |
|------|--------|---------|
| `dotnet-host/SocketIoSidecar/SidecarOptions.cs` | Modify | Thêm `MaxQueuedCommands` (default `1000` — resolves SPEC Open Question #1) |
| `dotnet-host/SocketIoSidecar/SidecarExceptions.cs` | Create | `SidecarQueueFullException : Exception` (resolves SPEC Open Question #2 — class riêng, không tái dùng `InvalidOperationException`, để caller phân biệt bằng catch-type) |
| `dotnet-host/SocketIoSidecar/SocketIoSidecarHost.cs` | Modify | Thêm outbound queue (bounded, nested private class), `_knownClients` registry, flush-on-reconnect, synthetic disconnect-on-crash |
| `docs/reports/REPORT-sidecar-ipc-alternatives.md` | Create | Tài liệu khảo sát (không code) — AC-5 của SPEC |

> Không sửa: `node-sidecar/server.js`, `dotnet-host/SocketIoSidecar/SidecarEvents.cs` (đã có sẵn `Reason` dạng `string?` trên `ClientDisconnectedEventArgs`, đủ dùng — không cần đổi struct), `SampleApp`/`SampleApp2`, `socketionet/`, `stress-test/`, `process-monitor/`.

---

## 2. Steps (theo thứ tự dependency)

**[SID-01]** Modify `SidecarOptions.cs`
- Thêm property: `public int MaxQueuedCommands { get; init; } = 1000;`
- Đặt ngay dưới `RestartBackoff`, kèm doc-comment ngắn: hàng đợi outbound khi control channel đứt lúc sidecar restart.

**[SID-02]** Create `SidecarExceptions.cs`
```
namespace SkyAgent.SocketIoSidecar;

public sealed class SidecarQueueFullException : Exception
{
    public SidecarQueueFullException(string message) : base(message) { }
}
```

**[SID-03]** Modify `SocketIoSidecarHost.cs` — thêm nested class `OutboundQueue`
- Private nested class (không tách file riêng — nội bộ, không ai dùng ngoài host này):
  ```
  private sealed class OutboundQueue
  {
      private readonly ConcurrentQueue<object> _items = new();
      private readonly int _capacity;
      private int _count;

      public OutboundQueue(int capacity) => _capacity = capacity;

      public bool TryEnqueue(object message)
      {
          if (Interlocked.Increment(ref _count) > _capacity)
          {
              Interlocked.Decrement(ref _count);
              return false;
          }
          _items.Enqueue(message);
          return true;
      }

      public bool TryPeek(out object? message) => _items.TryPeek(out message);

      public bool TryDequeue(out object? message)
      {
          if (_items.TryDequeue(out message))
          {
              Interlocked.Decrement(ref _count);
              return true;
          }
          return false;
      }
  }
  ```
- Thêm field: `private readonly OutboundQueue _outboundQueue;`, khởi tạo trong constructor: `_outboundQueue = new OutboundQueue(options.MaxQueuedCommands);`

**[SID-04]** Modify `SocketIoSidecarHost.cs` — refactor `SendAsync` thành queue-aware
- Tách phần ghi TCP ra helper riêng:
  ```
  private async Task WriteMessageAsync(TcpClient client, object message, CancellationToken ct)
  {
      var json = JsonSerializer.Serialize(message);
      var bytes = Encoding.UTF8.GetBytes(json + "\n");
      await _writeLock.WaitAsync(ct).ConfigureAwait(false);
      try { await client.GetStream().WriteAsync(bytes, ct).ConfigureAwait(false); }
      finally { _writeLock.Release(); }
  }
  ```
- `SendAsync` mới:
  ```
  private async Task SendAsync(object message, CancellationToken ct)
  {
      var client = _controlClient;
      if (client is null)
      {
          if (!_outboundQueue.TryEnqueue(message))
              throw new SidecarQueueFullException(
                  $"Sidecar outbound queue is full (max={_options.MaxQueuedCommands}); command rejected.");
          return; // queued — will be flushed once the control channel reconnects
      }
      await WriteMessageAsync(client, message, ct).ConfigureAwait(false);
  }
  ```
- Tất cả các hàm public gọi `SendAsync` (`EmitToSocketAsync`, `EmitToRoomAsync`, `BroadcastAsync`, `AckAsync`, `JoinRoomAsync`, `LeaveRoomAsync`, `DisconnectClientAsync`) giữ nguyên, không cần sửa — chúng gọi `SendAsync` nên tự động được hưởng hành vi mới.

**[SID-05]** Modify `SocketIoSidecarHost.cs` — flush queue khi control channel reconnect
- Thêm method:
  ```
  private async Task FlushQueueAsync(TcpClient client, CancellationToken ct)
  {
      while (_outboundQueue.TryPeek(out var message))
      {
          try
          {
              await WriteMessageAsync(client, message!, ct).ConfigureAwait(false);
              _outboundQueue.TryDequeue(out _); // remove only after a successful send
          }
          catch (Exception ex)
          {
              _log($"[sidecar] flush interrupted, {message} left in queue: {ex.Message}");
              break; // leave remaining items for the next reconnect
          }
      }
  }
  ```
- Trong `LaunchOnceAsync`, ngay sau dòng `_controlClient = controlClient;` (trước khi `var readLoop = RunControlReadLoopAsync(...)`), gọi:
  ```
  await FlushQueueAsync(controlClient, ct).ConfigureAwait(false);
  ```

**[SID-06]** Modify `SocketIoSidecarHost.cs` — theo dõi `_knownClients` và bắn synthetic disconnect
- Thêm field: `private readonly ConcurrentDictionary<string, string> _knownClients = new();`
- Trong `DispatchControlLine`, case `"connect"`: sau khi `ClientConnected?.Invoke(...)`, thêm `_knownClients[socketId] = ns;` (dùng lại biến `socketId`/`namespace` đã parse — đặt tên biến tạm rõ ràng khi sửa, ví dụ gán `root.GetProperty("socketId").GetString()!` vào 1 biến trước khi dùng 2 lần).
- Trong `DispatchControlLine`, case `"disconnect"`: sau khi `ClientDisconnected?.Invoke(...)`, thêm `_knownClients.TryRemove(socketId, out _);`.
- Thêm method:
  ```
  private void FireSyntheticDisconnectsAndClear()
  {
      var reason = _stopRequested ? "sidecar_stopped" : "sidecar_restart";
      foreach (var kvp in _knownClients)
      {
          ClientDisconnected?.Invoke(this, new ClientDisconnectedEventArgs
          {
              SocketId = kvp.Key,
              Namespace = kvp.Value,
              Reason = reason,
          });
      }
      _knownClients.Clear();
  }
  ```
- Gọi `FireSyntheticDisconnectsAndClear();` trong `LaunchOnceAsync`, ngay trước dòng `_process = null; _controlClient = null;` ở cuối method (đây là điểm đã xác nhận instance sidecar cũ đã chết, trước khi supervisor loop quay lại relaunch hoặc kết thúc hẳn).

**[SID-07]** Create `docs/reports/REPORT-sidecar-ipc-alternatives.md`
- Khảo sát (văn bản thuần, không code), tối thiểu các phần sau (đúng AC-5 của SPEC):
  1. Hiện trạng: mô tả ngắn chi phí serialize 2 lần hiện tại (JSON socket.io packet → JSON NDJSON → .NET object) và transport hiện tại (TCP loopback).
  2. Phương án đổi encoding: MessagePack hoặc Protobuf thay JSON cho control channel — ưu/nhược (giảm CPU serialize + kích thước message, nhưng cần thêm thư viện ở cả 2 phía Node & .NET, mất tính "đọc được bằng mắt" của NDJSON khi debug).
  3. Phương án đổi transport: Unix domain socket / Windows named pipe thay TCP loopback — ưu/nhược (giảm overhead TCP/IP stack cho giao tiếp cùng máy, nhưng Windows cần named pipe code riêng biệt với Unix domain socket, thêm nhánh platform-specific).
  4. Ít nhất 1 phương án đổi kiến trúc khác hẳn — ví dụ: dùng shared memory ring buffer, hoặc loại bỏ hoàn toàn hop Node (chuyển hẳn sang lib .NET thuần như `SocketIoNet.Core`, đánh đổi lấy rủi ro đã nêu ở báo cáo so sánh trước) — nêu rõ đây là đánh đổi giữa hiệu năng và độ trưởng thành/an toàn của protocol.
  5. Kết luận: không chọn thay người dùng — chỉ tổng hợp bảng ưu/nhược để người dùng tự quyết định bước tiếp theo.
- Tham chiếu chéo tới `docs/reports/REPORT-socketio-dotnet-approach-comparison.md` đã có (dùng `[[...]]`-style link nội bộ hoặc link Markdown thường tới file đó) để tránh lặp lại nội dung đã phân tích.

---

## 3. DI Registration

Không áp dụng — `SocketIoSidecarHost` được khởi tạo trực tiếp bằng constructor (`new SocketIoSidecarHost(options, log)`), không qua DI container trong phạm vi POC này.

---

## 4. DB/API/Config changes

No DB/API changes.

**Config:** `SidecarOptions.MaxQueuedCommands` = `1000` (mặc định, có thể override khi khởi tạo `SidecarOptions`).

---

## 5. Cursor Notes

- Đây là C#/.NET 6 (console host project, không phải CQRS/MediatR) — bỏ qua phần template chung về Command/Query/Handler/Repository.
- Giữ nguyên toàn bộ public API hiện có của `SocketIoSidecarHost` (`EmitToSocketAsync`, `BroadcastAsync`, v.v.) — chỉ thay đổi hành vi nội bộ của `SendAsync`, không đổi signature các hàm public (dù SPEC cho phép đổi tự do, không có lý do gì phải đổi — giữ API ổn định hơn, tránh thay đổi không cần thiết).
- `OutboundQueue` là nested private class trong `SocketIoSidecarHost.cs` — không tách file riêng, vì không ai khác cần dùng lại class này (giữ đúng nguyên tắc "no unnecessary abstraction/files").
- `SidecarQueueFullException` **phải** tách file riêng (`SidecarExceptions.cs`) để khớp quy ước hiện có của project — mỗi "khái niệm" (events, options, exceptions) đều có file riêng theo tên (`SidecarEvents.cs`, `SidecarOptions.cs`).
- Toàn bộ thao tác trên `_knownClients`/`_outboundQueue` phải thread-safe (dùng `ConcurrentDictionary`/`ConcurrentQueue` + `Interlocked`) vì `DispatchControlLine` (đọc control channel) và `LaunchOnceAsync` (supervisor loop) chạy trên các task/thread khác nhau.
- KHÔNG sửa: `node-sidecar/server.js` — toàn bộ thay đổi nằm ở phía .NET host, vì Node sidecar không cần biết về hàng đợi hay registry này.
- Sau khi code xong, chạy lại `dotnet build dotnet-host/SkyAgentSocketIoSidecarPoc.sln` để xác nhận không có lỗi biên dịch, và nên viết 1 kịch bản test thủ công: chạy `SampleApp`, kill tiến trình `node` giữa chừng (giả lập crash), gọi 1 vài lệnh emit trong lúc nó restart, xác nhận: (a) không bị exception ngay, (b) sau khi `node` sống lại, lệnh đó thực sự được gửi, (c) `ClientDisconnected` với `Reason="sidecar_restart"` được bắn cho các client đã biết trước đó.
