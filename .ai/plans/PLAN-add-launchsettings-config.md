# PLAN-add-launchsettings-config

**Status:** Draft
**Created:** 2026-12-08
**Source:** SPEC-add-launchsettings-config.md (APPROVED)

---

## 1. Scope

Thêm đúng **một file mới**: `dotnet-host/SampleApp/Properties/launchSettings.json`, cho project console app `SampleApp`, để Rider tự nhận diện run configuration. Không sửa `Program.cs`, không sửa `SampleApp.csproj`, không đổi logic port/host của `SocketIoSidecarHost`.

## 2. Files Inspected

- `dotnet-host/SampleApp/SampleApp.csproj` — SDK `Microsoft.NET.Sdk`, `OutputType=Exe`, `TargetFramework=net8.0`, `ProjectReference` → `SocketIoSidecar.csproj`. Không có `<StartupObject>` hay property gì đặc biệt khác.
- `dotnet-host/SampleApp/Program.cs` — console script, hard-code `SidecarOptions` (`SocketIoPort=4000`, `ControlPort=4001`...), tính `ServerScriptPath` bằng `AppContext.BaseDirectory` đi lên 4 cấp (`../../../../node-sidecar/server.js`).
- `dotnet-host/SampleApp/.idea/.idea.SampleApp.dir/.idea/` — xác nhận Rider đang mở **trực tiếp theo thư mục project** (không có `.sln`), chỉ có `indexLayout.xml` và `projectSettingsUpdater.xml`, chưa có run configuration (`.idea/.idea.SampleApp.dir/.idea/runConfigurations/` không tồn tại).
- Toàn repo: không có file `.sln` nào, không có `Properties/launchSettings.json` nào đã tồn tại.

## 3. Files Expected To Change

- **New:** `dotnet-host/SampleApp/Properties/launchSettings.json`

Không file nào khác bị sửa.

## 4. Current Architecture Understanding

`SampleApp` không theo Clean Architecture (Domain/Application/Infrastructure/Web) như mô tả trong `docs/project_overview.md` — đây là một console demo app độc lập (top-level statements trong `Program.cs`), chỉ có 1 project reference tới `SocketIoSidecar` (class library chứa `SocketIoSidecarHost`, `SidecarOptions`). Không có DI container, không có appsettings, không có web layer. `docs/project_overview.md` và `docs/codebase/*.md` vẫn là template trống — không áp dụng được cho project này, nên PLAN này dựa hoàn toàn trên code thực tế đã đọc ở trên.

## 5. Design Approach

Dùng format `launchSettings.json` chuẩn của .NET SDK (`$schema` + `profiles`), với **1 profile duy nhất** kiểu `"Project"` (không dùng `"IISExpress"` vì không phải web app, không cần `iisSettings`/`applicationUrl`). Rider đọc file này qua MSBuild property `<DefaultItemExcludes>`/`Content` convention chuẩn — không cần sửa `.csproj` vì `Properties/launchSettings.json` được SDK tự động nhận diện theo convention path, miễn là `OutputType=Exe` (đã đúng).

`workingDirectory` sẽ **không set** (bỏ trống / dùng default của Rider là thư mục chứa `.csproj`), vì:
- Giữ `AppContext.BaseDirectory` resolve path tới `node-sidecar/server.js` đúng như hiện tại (base directory luôn là `bin/Debug/net8.0/`, không phụ thuộc working directory).
- Tránh rủi ro đổi `workingDirectory` làm lệch logic tính `repoRoot` trong `Program.cs` (biến này dùng `AppContext.BaseDirectory`, không dùng `Environment.CurrentDirectory`, nên `workingDirectory` thực ra không ảnh hưởng tới `ServerScriptPath` — xác nhận lại Open Question #2 trong SPEC là không cần thay đổi gì thêm).

`environmentVariables` set `DOTNET_ENVIRONMENT=Development` theo assumption đã chốt ở `/ask`, dù `Program.cs` hiện tại không đọc biến này — chỉ để sẵn convention chuẩn cho tương lai, không gây lỗi.

## 6. Step-by-step Implementation

1. Tạo thư mục `dotnet-host/SampleApp/Properties/` (nếu chưa có).
2. Tạo file `dotnet-host/SampleApp/Properties/launchSettings.json` với nội dung:
   ```json
   {
     "$schema": "https://json.schemastore.org/launchsettings.json",
     "profiles": {
       "SampleApp": {
         "commandName": "Project",
         "environmentVariables": {
           "DOTNET_ENVIRONMENT": "Development"
         }
       }
     }
   }
   ```
3. Không sửa `SampleApp.csproj` — SDK tự nhận `Properties/launchSettings.json` theo convention, không cần `<ItemGroup>` khai báo thủ công (Rider/dotnet SDK tooling tự treat đây là `None`/`Content` item ẩn).
4. Báo developer reload project trong Rider: **File → Reload All from Disk**, hoặc re-open thư mục `SampleApp` để Rider re-scan và tạo run configuration mới trong `.idea/.idea.SampleApp.dir/.idea/runConfigurations/` (file này được Rider tự sinh, không cần tạo tay).

## 7. Data Model Changes

Không có — không liên quan database/entity.

## 8. API Changes

Không có — `SampleApp` không expose HTTP API.

## 9. Config Changes

- Thêm mới: `dotnet-host/SampleApp/Properties/launchSettings.json` (profile `SampleApp`, env var `DOTNET_ENVIRONMENT=Development`).
- Không đổi: `SidecarOptions` trong `Program.cs` (port 4000/4001, host, `ServerScriptPath`) — giữ nguyên hard-code như SPEC đã xác định là out-of-scope.

## 10. Test Plan

Vì đây là thay đổi config, không có unit/integration test tự động phù hợp. Verify bằng manual steps:

1. Sau khi thêm file, mở Rider → reload project → xác nhận run configuration "SampleApp" xuất hiện trong dropdown Run/Debug (AC-2).
2. Bấm Run → quan sát console output có dòng `"Sidecar running. Press Ctrl+C to stop."` và không có exception liên quan tới `ServerScriptPath` (AC-3).
3. Verify `node-sidecar/server.js` được spawn thành công (log từ `SocketIoSidecarHost`, không có `[app] sidecar error:` xuất hiện ngay khi start).
4. (Optional) Thêm tạm 1 dòng `Console.WriteLine(Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"))` để verify AC-5, rồi revert lại — không commit thay đổi debug này.
5. Verify `git diff` / `git status` chỉ hiện 1 file mới (`Properties/launchSettings.json`), không có file nào khác bị thay đổi (AC-4).

## 11. Risks

- **Thấp.** Rủi ro lớn nhất là Rider không tự nhận profile ngay (cần reload) — đã note trong Edge Cases của SPEC.
- Nếu sau này ai đó set `workingDirectory` khác trong profile mà không hiểu `ServerScriptPath` dùng `AppContext.BaseDirectory` (không phụ thuộc working directory), có thể nhầm tưởng cần đổi path — đã ghi rõ trong Design Approach để tránh nhầm lẫn tương lai.

## 12. Rollback Plan

Xóa file `dotnet-host/SampleApp/Properties/launchSettings.json` (và thư mục `Properties/` nếu trống). Không ảnh hưởng gì khác vì không có file nào khác bị thay đổi.

---

**PLAN saved:** `.ai/plans/PLAN-add-launchsettings-config.md`

**Do you approve this PLAN?**
Reply `APPROVED CODE` to proceed to implementation.
