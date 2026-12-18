# CareConnect — HL7 Integration Engine

Multi-client .NET 8 MVC application for HL7 healthcare message integration with FHIR mapping, transport configuration, routing rules, retry management, compliance controls, and real-time monitoring.

## Tech Stack
- **Framework**: .NET 8 ASP.NET Core MVC (.cshtml views)
- **Auth**: ASP.NET Core Identity (cookie-based)
- **Database**: SQL Server / LocalDB via Entity Framework Core 8
- **Colors**: White / `#F68026` (Orange) / `#004B8E` (Blue)

---

## Quick Start

### Prerequisites
- Visual Studio 2022 (17.8+) **or** VS Code + .NET 8 SDK
- SQL Server 2019+ **or** SQL Server LocalDB (included with Visual Studio)

### Steps

1. **Open solution**
   ```
   File → Open → Solution → CareConnect.sln
   ```

2. **Check connection string** in `appsettings.json`
   ```json
   "DefaultConnection": "Server=(localdb)\\mssqllocaldb;Database=CareConnect;Trusted_Connection=True"
   ```
   Change `(localdb)\\mssqllocaldb` to your SQL Server instance if needed.

3. **Run EF Core migrations** (Package Manager Console)
   ```powershell
   Add-Migration InitialCreate
   Update-Database
   ```
   Or via CLI:
   ```bash
   dotnet ef migrations add InitialCreate
   dotnet ef database update
   ```

4. **Run the application** — `F5` in Visual Studio or:
   ```bash
   dotnet run
   ```

5. **Login** at `https://localhost:5001`

---

## Demo Credentials

| Role           | Email                                | Password       |
|----------------|--------------------------------------|----------------|
| SuperAdmin     | admin@careconnect.com                | Admin@12345    |
| ClientAdmin    | clientadmin@generalhospital.com      | Client@12345   |
| ChannelManager | channelmgr@generalhospital.com       | Channel@12345  |

---

## Role Permissions

| Feature            | SuperAdmin | ClientAdmin | ChannelManager | ReadOnly |
|--------------------|:----------:|:-----------:|:--------------:|:--------:|
| Manage Clients     | ✓          | —           | —              | —        |
| Manage Channels    | ✓          | ✓           | ✓              | —        |
| View Dashboard     | ✓          | ✓           | ✓              | ✓        |
| Transformation     | ✓          | ✓           | ✓              | —        |
| Monitoring         | ✓          | ✓           | ✓              | ✓        |
| Compliance         | ✓          | ✓           | —              | —        |
| Manage Users       | ✓          | ✓           | —              | —        |

---

## Project Structure

```
CareConnect/
├── Controllers/
│   ├── AccountController.cs      # Login, logout, user management
│   ├── DashboardController.cs    # Dashboard + live stats AJAX
│   ├── ClientController.cs       # Multi-tenant client CRUD (SuperAdmin)
│   ├── ChannelController.cs      # HL7 channel CRUD + routing/mappings
│   └── OtherControllers.cs       # Home, Monitoring, Compliance, Transformation
├── Data/
│   └── AppDbContext.cs            # EF Core DbContext + Seeder
├── Models/
│   └── Models.cs                  # ApplicationUser, Client, HL7Channel, etc.
├── Services/
│   └── Services.cs                # HL7Parser, FhirMapper, MessageLog, Audit
├── ViewModels/
│   └── ViewModels.cs              # All view models
├── Views/
│   ├── Account/                   # Login, Users, CreateUser, AccessDenied
│   ├── Channel/                   # Index, Create, Edit + _ChannelForm partial
│   ├── Client/                    # Index, Create, Edit + _ClientForm partial
│   ├── Compliance/                # Index (per-channel HIPAA settings)
│   ├── Dashboard/                 # Index (stats, message feed, channel status)
│   ├── Monitoring/                # Index + AuditLogs
│   ├── Transformation/            # Index (field mappings + live FHIR preview)
│   └── Shared/                    # _Layout.cshtml, _ViewStart.cshtml
├── wwwroot/
│   ├── css/site.css               # Complete stylesheet
│   └── js/site.js                 # Toast auto-dismiss
├── Program.cs                     # DI, Identity, middleware pipeline
├── appsettings.json               # Connection string, logging
└── CareConnect.sln              # Visual Studio solution file
```

---

## Modules

| Module           | Description |
|------------------|-------------|
| **Transport**    | MLLP, HTTP POST, SFTP, File polling, Database source/destination connectors |
| **Routing**      | JavaScript pre-filter + rule-based routing (if MSH.9.1 equals ADT → FHIR) |
| **Retry**        | Exponential / linear / fixed backoff, dead-letter queue |
| **Compliance**   | HIPAA toggles, HL7/FHIR version, audit log config, PHI masking |
| **Monitoring**   | Message log table, throughput by type, alert thresholds |
| **Transformation**| Field mappings, transformer script, live FHIR R4 / SQL / JSON preview |

---

## Seeded Demo Data

- **Client**: General Hospital (GH001)
- **Channels**: ADT→FHIR, Lab Results→FHIR, Orders→Audit DB
- **Field mappings**: PID.3.1 → Patient.identifier, PID.5 → name, PID.7 → birthDate, PID.8 → gender
- **Routing rules**: ADT → FHIR Server, ORU → FHIR Server, default → Audit DB
- **Message logs**: 80 sample messages with mixed statuses

## Testing, availability and load

- Automated tests: `dotnet test CareConnect.Tests`
- Health checks, two-server layout and load test: see `docs/HIGH-AVAILABILITY.md`
- Draft the Message Builder fields from a sample: Message Builder, "Draft from a sample"

### Mapping designer and delivery proof

- Field mappings saved in the Transformation designer are applied to **JSON and FHIR R4** output of **HL7 v2** input. Source = HL7 path (`PID.5.1`), target = a path in the output (`patient.name[0].family`), rule = `YYYYMMDD→YYYY-MM-DD`, `M→male, F→female`, `trim`, `upper`, `lower` or `default=text`. A mapping that cannot be applied is listed in the message's mapping notes and never blocks the message. XML, SQL and HL7 v2 output are not changed by mappings.
- `dotnet test CareConnect.Tests` runs the mapping tests and the golden-file tests over every sample in `Samples/HL7`. The first run writes `CareConnect.Tests/Golden/*.txt`; review and commit them. Set `UPDATE_GOLDEN=1` to accept intended changes.
- `scripts/Test-Delivery-EndToEnd.ps1` sends every sample through a live channel to the built-in echo receiver and checks the ACK and what arrived.

### Setup check, Docker, starter interfaces
- **Setup check** (menu: Operations, admins only) tests the database, each active channel's listener port and its destination. It opens connections only and sends nothing.
- `docker compose up -d` starts CareConnect and SQL Server (set `SA_PASSWORD` first; put a TLS reverse proxy in front before exposing port 8080). Not yet built or run here.
- `docs/STARTER-INTERFACES.md` lists suggested settings for each message type. `docs/SECURITY-SUMMARY.md` and `docs/BAA-TEMPLATE.md` are drafts for buyer review.
