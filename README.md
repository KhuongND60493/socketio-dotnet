# SkyAgent Socket.IO Sidecar (PoC)

Mục tiêu: cho SkyAgent (.NET Core) đóng vai trò **Socket.IO server** mà không cần
viết lại protocol Engine.IO/Socket.IO — bằng cách chạy chính engine gốc
(`socket.io` npm) trong 1 process Node.js riêng ("sidecar"), và để .NET Core
giao tiếp với nó qua một kênh control nội bộ. SkyAgent không bao giờ đụng vào
Node hay giao thức socket.io trực tiếp — chỉ gọi các hàm C# bình thường.

Đã test end-to-end trong repo này (`node-sidecar/test/e2e-smoke.js`): connect,
event + ack, server-push emit, disconnect — toàn bộ chiều đi/về đều chạy đúng.
Phần .NET (`dotnet-host/`) được viết đầy đủ nhưng **chưa compile được trong môi
trường tạo ra nó** (không có .NET SDK ở đây) — build thử bằng `dotnet build`
trên máy bạn trước khi đưa vào SkyAgent thật.

## Kiến trúc

```
                 LAN (POS, KDS, máy in...)
                         │  WebSocket / polling
                         ▼
   ┌─────────────────────────────────────┐
   │   node-sidecar/server.js            │   ← engine socket.io GỐC, không sửa
   │   (socket.io npm, nguyên bản)        │     logic nghiệp vụ gì trong này
   └───────────────┬─────────────────────┘
                   │ NDJSON qua TCP loopback (chỉ 127.0.0.1)
                   ▼
   ┌─────────────────────────────────────┐
   │ SocketIoSidecarHost (.NET)           │   ← spawn + giám sát process Node,
   │ - spawn/restart node process         │     parse NDJSON thành event C#
   │ - đọc/ghi control channel            │
   │ - expose event/method C# thuần       │
   └───────────────┬─────────────────────┘
                   ▼
        Logic nghiệp vụ SkyAgent (PaymentHub, SQLite, ...)
```

Hai cổng độc lập mà `server.js` mở:

| Cổng | Việc gì nghe | Ai được phép nối vào |
|---|---|---|
| `SOCKETIO_PORT` (mặc định 4000) | Socket.IO thật — client (POS, máy in...) | Toàn bộ LAN của store |
| `CONTROL_PORT` (mặc định 4001) | NDJSON control channel | **Chỉ** process .NET đã spawn ra nó (bind `127.0.0.1`) |

## Cấu trúc thư mục

```
node-sidecar/
  server.js              # sidecar — chạy engine socket.io gốc
  package.json
  test/e2e-smoke.js       # smoke test giả lập .NET host + 1 client thật

dotnet-host/
  SocketIoSidecar/        # class library: SocketIoSidecarHost + options/events
  SampleApp/              # console app minh hoạ cách dùng
```

## Giao thức control channel (NDJSON — mỗi dòng 1 JSON object)

### Node → .NET (sự kiện từ client)

| `type` | Nghĩa | Field chính |
|---|---|---|
| `connect` | Client vừa kết nối | `socketId`, `namespace`, `handshake` |
| `event` | Client emit 1 event | `socketId`, `namespace`, `event`, `data` (mảng args), `ackId` (nếu client cần ack) |
| `disconnect` | Client ngắt kết nối | `socketId`, `namespace`, `reason` |
| `error` | Lỗi phía socket | `socketId?`, `message` |
| `pong` | Phản hồi health-check | — |

### .NET → Node (lệnh)

| `type` | Nghĩa | Field chính |
|---|---|---|
| `emit` | Gửi event tới client/room/tất cả | `target: {kind: "socket"\|"room"\|"broadcast", id?, room?}`, `event`, `data` |
| `ack` | Resolve 1 ack đang chờ | `ackId`, `data` |
| `join` / `leave` | Thêm/bỏ socket khỏi room | `socketId`, `room` |
| `disconnect` | Ngắt kết nối 1 client | `socketId`, `close` |
| `ping` | Health-check | — |

Mọi field không map được sẽ bị sidecar trả về `{"type":"error",...}` — rất hữu
ích khi debug sai lệch giao thức giữa 2 phía.

## Cách dùng thử ngay (đã verify chạy được)

```bash
cd node-sidecar
npm install
npm install --no-save socket.io-client   # chỉ để chạy test
node test/e2e-smoke.js                   # phải in toàn "ok:" và exit 0
```

## Tích hợp vào SkyAgent (.NET Core)

1. **Copy `node-sidecar/`** vào cạnh thư mục publish của SkyAgent (ví dụ
   `/opt/skyagent/sidecar/`), chạy `npm install --omit=dev` ở máy đích (hoặc
   build sẵn `node_modules` rồi copy nguyên cụm theo đúng kiến trúc CPU của máy
   đích — một số package native sẽ không chạy cross-arch).

2. **Thêm project reference** tới `SocketIoSidecar.csproj` trong solution
   SkyAgent, hoặc copy thẳng 3 file `.cs` vào project hiện có nếu bạn không
   muốn tách solution riêng.

3. **Khởi tạo 1 instance** (singleton — mỗi SkyAgent chỉ cần 1 sidecar):

```csharp
var sidecar = new SocketIoSidecarHost(new SidecarOptions
{
    ServerScriptPath = "/opt/skyagent/sidecar/server.js",
    SocketIoHost = "0.0.0.0",   // để POS trong LAN kết nối được
    SocketIoPort = 4000,
    ControlPort = 4001,
}, log: logger.LogInformation); // hoặc ILogger bất kỳ

sidecar.ClientEvent += async (_, e) =>
{
    // route theo e.EventName vào đúng handler nghiệp vụ hiện có của SkyAgent
};

await sidecar.StartAsync();
```

   Nếu SkyAgent chạy như Generic Host (`IHost`), bọc đoạn `StartAsync`/
   `StopAsync` trong 1 `IHostedService` để vòng đời sidecar ăn theo vòng đời
   app — không cần tự quản thread riêng.

4. **Thay dần các lời gọi JPOS hiện có** bằng `sidecar.EmitToSocketAsync(...)`
   / `EmitToRoomAsync(...)` / `BroadcastAsync(...)` — đây chính là điểm JPOS
   được "retire" dần, logic nghiệp vụ chuyển hẳn vào SkyAgent, phần transport
   vẫn do engine socket.io gốc đảm nhiệm.

## Vận hành & các điểm cần biết trước khi lên production

- **Tự restart**: nếu Node crash hoặc control channel rớt, `SocketIoSidecarHost`
  tự spawn lại theo backoff (`SidecarOptions.RestartBackoff`). Khi sidecar
  restart, **toàn bộ client đang kết nối sẽ bị rớt** — client cần dùng
  `socket.io-client` (có reconnect built-in) chứ không tự quản kết nối tay;
  phía nghiệp vụ nên coi `connect`/`disconnect` là sự kiện bình thường, không
  phải lỗi.
- **Bảo mật control channel**: chỉ bind `127.0.0.1`, không expose ra ngoài máy
  — nếu cần chạy sidecar và SkyAgent trên 2 container khác nhau, phải đổi
  sang mTLS hoặc ít nhất whitelist IP, đừng để trần như demo này.
- **CORS**: `server.js` đang để `origin: '*'` cho dễ test — production nên giới
  hạn theo domain/app thật.
- **Ack timeout**: mặc định 15s (`ACK_TIMEOUT_MS`), sau đó sidecar tự trả
  `{error:"ack_timeout"}` cho client để không bị treo vô thời hạn nếu .NET
  không kịp xử lý — chỉnh theo SLA nghiệp vụ thực tế.
- **Phiên bản Node**: pin version cụ thể (test ở đây dùng Node 22) khi deploy,
  đừng để trôi theo Node hệ thống.
- **Đo RAM/CPU thật**: chạy sidecar này với tải giả lập gần đúng 1 store (số
  connection, tần suất event) rồi đo bằng `ps -o rss,pcpu -p <pid>` trước khi
  quyết định rollout — số ước lượng (xem trao đổi trước) chưa phải số đo thật.

## Việc còn thiếu (không nằm trong phạm vi PoC này)

- Đóng gói Node runtime cùng app (ví dụ qua `pkg`/`nexe` hoặc chỉ require Node
  cài sẵn trên server) — hiện repo giả định `node` có sẵn trong PATH.
- Giám sát/metrics (Prometheus, log structured) cho riêng sidecar.
- Auth cho socket.io (hiện chưa có middleware xác thực handshake).
