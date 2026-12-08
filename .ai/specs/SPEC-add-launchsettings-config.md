# SPEC-add-launchsettings-config

**Status:** Draft
**Created:** 2026-12-08
**Author:** AI-assisted (ROMIO Workflow)
**Source:** Requirement Summary from /ask phase

---

## 1. Goal

Cho phép developer chạy/debug project `SampleApp` (console app .NET 8) trực tiếp từ Rider bằng cách thêm file `launchSettings.json` chuẩn, thay vì phải tự cấu hình chạy thủ công.

## 2. Background / Context

`SampleApp` hiện là một console app (OutputType=`Exe`, `net8.0`) dùng để demo cách SkyAgent sẽ wire-up `SocketIoSidecarHost` (từ project `SocketIoSidecar`). Project hiện **chưa có** thư mục `Properties/` hay file `launchSettings.json`, nên Rider không có run profile có sẵn — developer phải tự tạo run configuration bằng tay mỗi lần, hoặc không chạy được ngay khi mở project.

## 3. Current Behavior

- `dotnet-host/SampleApp/SampleApp.csproj`: SDK `Microsoft.NET.Sdk`, `OutputType=Exe`, `TargetFramework=net8.0`, tham chiếu `ProjectReference` tới `..\SocketIoSidecar\SocketIoSidecar.csproj`.
- `Program.cs` không đọc config từ `appsettings.json` hay biến môi trường — toàn bộ `SidecarOptions` (host/port cho Socket.IO và control channel) được hard-code trong code:
  - `SocketIoHost = "0.0.0.0"`, `SocketIoPort = 4000`
  - `ControlHost = "127.0.0.1"`, `ControlPort = 4001`
- `ServerScriptPath` được tính từ `AppContext.BaseDirectory` đi lên 4 cấp để tới `node-sidecar/server.js` — tức là **phụ thuộc vào vị trí thư mục build output**, không phải biến môi trường.
- Không có file `Properties/launchSettings.json` trong `SampleApp`.
- Không có `.sln` ở `dotnet-host/` — Rider có thể đang mở trực tiếp từ `.csproj` hoặc từ thư mục.

## 4. Expected Behavior

1. Thêm file `dotnet-host/SampleApp/Properties/launchSettings.json`.
2. File khai báo ít nhất 1 profile loại `Project` (console app, không phải IIS/IISExpress vì đây không phải web app) với:
   - `commandName: "Project"`
   - `workingDirectory` trỏ đúng tới thư mục output/project để `ServerScriptPath` trong `Program.cs` vẫn resolve đúng tới `node-sidecar/server.js`.
   - `environmentVariables` tối thiểu có `DOTNET_ENVIRONMENT: "Development"`.
3. Rider reload project → tự nhận diện profile trong `launchSettings.json` và hiển thị trong danh sách Run Configurations.
4. Developer bấm Run (hoặc Debug) → `SampleApp` khởi chạy, tự start `node-sidecar/server.js` thông qua `SocketIoSidecarHost`, log ra console `"Sidecar running. Press Ctrl+C to stop."`.
5. Không thay đổi logic trong `Program.cs` (port, host, script path) — chỉ thêm file config để Rider có run profile.

## 5. Business Rules

- BR-1: File config phải đúng tên và vị trí chuẩn của .NET: `Properties/launchSettings.json` (không phải `.vscode/launch.json` hoặc Rider `.run/*.xml`).
- BR-2: Không sửa `SampleApp.csproj` hoặc `Program.cs` trừ khi việc thêm `launchSettings.json` yêu cầu (ví dụ không cần `<UserSecretsId>` cho console app này).
- BR-3: Profile không khai báo `applicationUrl` / Kestrel settings vì `SampleApp` không phải ASP.NET Core Web App — không có HTTP server nào được host bởi chính `SampleApp`.
- BR-4: Giá trị `workingDirectory` phải đảm bảo đường dẫn tương đối trong `Program.cs` (`AppContext.BaseDirectory` → lên 4 cấp → `node-sidecar/server.js`) vẫn resolve đúng khi chạy từ Rider.

## 6. System Flow

```
[Developer] → [Rider Run button]
  → [launchSettings.json profile "SampleApp"]
  → [dotnet exec SampleApp.dll với environmentVariables đã khai báo]
  → [Program.cs: new SocketIoSidecarHost(options) → StartAsync()]
  → [node-sidecar/server.js được spawn]
  → [Console log "Sidecar running..."]
```

## 7. Input / Output

### Input

| Field | Type | Description | Required | Validation |
|-------|------|-------------|----------|------------|
| profiles.SampleApp.commandName | string | Luôn là `"Project"` | Yes | Phải đúng giá trị `"Project"` |
| profiles.SampleApp.environmentVariables.DOTNET_ENVIRONMENT | string | Môi trường chạy | Yes | `"Development"` theo assumption đã chốt ở /ask |
| profiles.SampleApp.workingDirectory | string | Thư mục làm việc khi chạy | Optional | Nếu set, phải để `ServerScriptPath` trong Program.cs vẫn trỏ đúng `node-sidecar/server.js` |

### Output / Response

| Field | Type | Description |
|-------|------|-------------|
| `dotnet-host/SampleApp/Properties/launchSettings.json` | File | File config mới, Rider đọc để tạo run configuration |

## 8. Affected Modules

- [x] `dotnet-host/SampleApp/` — thêm `Properties/launchSettings.json` (file mới duy nhất)
- [ ] `dotnet-host/SocketIoSidecar/` — không thay đổi
- [ ] `node-sidecar/` — không thay đổi
- [ ] `SampleApp.csproj` — không thay đổi (trừ khi Rider tự thêm reference `Properties\launchSettings.json` vào `<ItemGroup>`, điều này là hành vi chuẩn và được phép)

## 9. Edge Cases

| Scenario | Expected Behavior |
|----------|-------------------|
| Rider không tự nhận diện file sau khi thêm | Developer reload/re-sync project trong Rider (File → Reload All from Disk, hoặc re-import .csproj) |
| Port 4000 hoặc 4001 đã bị process khác chiếm | Không thuộc scope của `launchSettings.json` — là vấn đề runtime của `SidecarOptions` trong code, ghi chú lại nhưng không sửa trong SPEC này |
| `node-sidecar/server.js` không tồn tại tại đường dẫn tính từ `workingDirectory` mới | App throw lỗi khi `StartAsync()` — cần đảm bảo `workingDirectory` không đổi vị trí tương đối của `node-sidecar/` so với `dotnet-host/SampleApp/bin/.../` |
| Chạy bằng `dotnet run` trực tiếp (không qua Rider) | `launchSettings.json` vẫn được `dotnet run` tự động áp dụng environment variables của profile đầu tiên (hoặc profile chỉ định bằng `--launch-profile`) |

## 10. Acceptance Criteria

- [ ] AC-1: File `dotnet-host/SampleApp/Properties/launchSettings.json` tồn tại, đúng format JSON hợp lệ.
- [ ] AC-2: Mở project trong Rider, run configuration cho `SampleApp` xuất hiện tự động (không cần tạo tay).
- [ ] AC-3: Bấm Run trong Rider → `SampleApp` chạy thành công, console in ra `"Sidecar running. Press Ctrl+C to stop."` mà không có lỗi path tới `node-sidecar/server.js`.
- [ ] AC-4: Không có thay đổi nào trong `Program.cs` hoặc `SocketIoSidecar` project.
- [ ] AC-5: Biến môi trường `DOTNET_ENVIRONMENT=Development` được set khi chạy qua profile này (có thể verify bằng `Environment.GetEnvironmentVariable`).

## 11. Out of Scope

- Không bao gồm Rider Run Configuration riêng (`.run/*.xml`) hay `.vscode/launch.json`.
- Không bao gồm việc đưa `SocketIoHost/Port`, `ControlHost/Port`, `ServerScriptPath` ra `appsettings.json` hoặc biến môi trường có thể override được (đây là thay đổi logic/code, không phải chỉ thêm config chạy) — nếu cần, phải là một SPEC riêng.
- Không bao gồm Docker/docker-compose setup.
- Không bao gồm sửa `SampleApp.csproj` để thêm `UserSecretsId` hoặc các thuộc tính ASP.NET Core (project này không phải web app).

## 12. Open Questions

| # | Question | Impact if Wrong |
|---|----------|-----------------|
| 1 | `dotnet-host/` không có file `.sln` — Rider đang mở theo `.csproj` riêng lẻ hay có `.sln` nằm ở nơi khác chưa được thấy? | Nếu Rider mở theo cách khác, vị trí/scope nhận diện `launchSettings.json` có thể khác (ví dụ cần mở đúng `SampleApp.csproj` làm solution gốc) |
| 2 | Có cần thêm biến môi trường nào khác ngoài `DOTNET_ENVIRONMENT` (ví dụ override port Socket.IO/control) hay giữ nguyên hard-code như hiện tại? | Nếu cần override, phải mở rộng Program.cs đọc từ env/config — vượt scope hiện tại, cần SPEC bổ sung |

---

**SPEC saved:** `.ai/specs/SPEC-add-launchsettings-config.md`

**Do you approve this SPEC?**
Reply `APPROVED` to continue to task planning.
