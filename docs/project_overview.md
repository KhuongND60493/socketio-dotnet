# [Project Name] — Project Overview

> **Trạng thái:** Template — chưa điền thông tin thực tế
> **Cập nhật lần cuối:** (chưa có)
> **Cách cập nhật:** Chạy `/generate-overview` trong Cursor để tự động scan và điền.
>
> ⚠️ File này là **knowledge base trung tâm** cho cả Cursor AI và Claude Code.
> **Cursor** đọc file này khi implement (`/implement`).
> **Claude** đọc file này khi viết SPEC (`/spec`) và PLAN (`/plan`).
> Giữ file này **luôn cập nhật** sau mỗi lần thay đổi architecture.

---

## 1. Thông tin dự án

| Field | Value |
|-------|-------|
| Tên project | [Project Name] |
| Runtime | .NET 6 |
| Database | PostgreSQL |
| Cache | Redis |
| Message bus | [Kafka / RabbitMQ / None] |
| Deployment | [On-premise / Docker / K8s] |
| Môi trường | Dev / Staging / Production |

---

## 2. Cấu trúc thư mục

```
[ProjectRoot]/
├── [ProjectName].Domain/           ← Domain entities, business rules, value objects
│   ├── Common/                     ← Base classes (BaseEntity, BaseAuditableEntity)
│   ├── Entities/                   ← Aggregate Roots, domain entities
│   ├── Enums/                      ← Domain enums
│   ├── Exceptions/                 ← Custom domain exceptions
│   └── ValueObjects/               ← Strongly-typed value objects
│
├── [ProjectName].Application/      ← Use cases, CQRS handlers, interfaces
│   ├── [FeatureA]/                 ← Feature-sliced folders
│   │   ├── Commands/               ← Command + Handler + Validator
│   │   └── Queries/                ← Query + Handler
│   ├── Common/
│   │   ├── Behaviors/              ← MediatR pipeline behaviors
│   │   └── Models/                 ← Shared DTOs, Result<T>
│   └── Interfaces/                 ← Contracts for infrastructure
│
├── [ProjectName].Infrastructure/   ← EF Core, repositories, external services
│   ├── Persistence/
│   │   ├── [DbContextName].cs
│   │   ├── Configurations/         ← EF entity configurations
│   │   ├── Migrations/
│   │   └── Repositories/
│   ├── Services/                   ← External service implementations
│   └── DependencyInjection.cs
│
└── [ProjectName].Web/              ← API controllers, middleware
    ├── Controllers/
    ├── Middleware/
    └── Program.cs
```

---

## 3. Architecture Patterns

### 3.1 Clean Architecture
- **Dependency direction:** Domain ← Application ← Infrastructure ← Web
- Domain có **zero** external dependencies
- Application chỉ depend vào Domain
- Infrastructure implement Application interfaces
- Web/API chỉ gọi qua MediatR — không business logic trong controller

### 3.2 CQRS với MediatR
```
Controller → MediatR.Send(command/query)
           → Pipeline Behaviors (validation, logging, transaction)
           → Handler → Repository → DB
```
- **Commands** → `IRequest<Result<T>>` → Handler → `UnitOfWork.SaveChangesAsync()`
- **Queries** → `IRequest<Result<T>>` → Handler → ReadRepository với `.AsNoTracking()`
- Mỗi Command/Query có Validator riêng (FluentValidation)

### 3.3 Repository + UnitOfWork
- `IRepository<T>` — write operations
- `IReadRepository<T>` — read-only, luôn AsNoTracking
- `IUnitOfWork` — commit transaction
- **Không** inject `DbContext` trực tiếp trong Application layer

### 3.4 Result Pattern
```csharp
// Mọi handler đều trả về Result<T> hoặc Result
Result.Success(value)
Result.Failure(SomeErrors.NotFound(id))
```

---

## 4. Domain Entities

> Điền tên thực tế của các entity sau khi chạy `/generate-overview` trong Cursor.

| Entity | Aggregate Root? | Key Properties | Quan hệ |
|--------|-----------------|----------------|---------|
| [EntityName] | Yes/No | [fields] | [related to] |

---

## 5. Key Flows

> Mô tả 3–5 luồng quan trọng nhất của hệ thống.

### Flow 1: [Tên flow]
```
[Actor] → [Endpoint] → [Command/Query] → [Handler] → [Repository] → [Outcome]
```

---

## 6. Conventions

### Naming
| Loại | Convention | Ví dụ |
|------|-----------|-------|
| Entity | PascalCase | `Order`, `StoreConfig` |
| Command | `[Action][Entity]Command` | `CreateOrderCommand` |
| Handler | `[Action][Entity]CommandHandler` | `CreateOrderCommandHandler` |
| Query | `Get[Entity]Query` | `GetOrderByIdQuery` |
| Repository interface | `I[Entity]Repository` | `IOrderRepository` |
| Error class | `[Entity]Errors` | `OrderErrors` |
| Config key | `PascalCase:PascalCase` | `MonitorAgent:KestrelUrl` |

### File placement
- Command + Handler + Validator → cùng folder: `Application/[Feature]/Commands/[Action][Entity]/`
- Query + Handler → `Application/[Feature]/Queries/[Action][Entity]/`
- Repository implementation → `Infrastructure/Persistence/Repositories/`

### .NET 6 constraints
- Không dùng primary constructors (C# 12)
- Không dùng collection expressions `[..]` (C# 12)
- Dùng Polly v7 `WaitAndRetryAsync` — không dùng Polly v8
- Dùng `Task.WhenAll` — không dùng tuple `.WhenAll()`

---

## 7. Infrastructure Highlights

### Database (PostgreSQL + EF Core 6)
- DbContext: `[DbContextName]`
- Connection pool: MaxPoolSize=50
- Migrations: `dotnet ef migrations add [Name] --project [InfraProject]`

### Cache (Redis)
- `IDistributedCache` — distributed cache
- `IMemoryCache` — in-process cache
- Cache keys pattern: `[entity]:[id]` hoặc `[entity]:[scope]:[key]`

### External Services
| Service | Interface | Notes |
|---------|-----------|-------|
| [ServiceName] | `I[ServiceName]` | Circuit breaker enabled |

---

## 8. Build & Run Commands

```bash
# Build
dotnet build [SolutionName].sln

# Run migrations
dotnet ef migrations add [Name] --project [InfraProject] --startup-project [WebProject]
dotnet ef database update --project [InfraProject] --startup-project [WebProject]

# Run
dotnet run --project [WebProject]

# Test
dotnet test
```

---

## 9. Getting Started (Developer Onboarding)

1. Clone repo và chạy `dotnet restore`
2. Copy `appsettings.Development.json.example` → `appsettings.Development.json`, điền connection strings
3. Chạy `dotnet ef database update` để apply migrations
4. Chạy `dotnet run --project [WebProject]`
5. Xem Swagger tại `http://localhost:[port]/swagger`

**Tips:**
- Mọi feature đi theo flow: Domain → Application → Infrastructure → Web
- Khi thêm entity mới: tạo EntityConfig trong `Infrastructure/Persistence/Configurations/`
- Validator dùng FluentValidation — xem ví dụ trong `Application/[Feature]/Commands/`
- Không viết business logic trong Controller — chỉ gọi `_mediator.Send()`
