# CareConnect — Demo & Test Guide

**Abhi Ram Software Solutions Private Limited**  
www.abhiramsoft.com | info@abhiramsoft.com

---

## Quick Start (Local Demo)

### 1. Prerequisites
- SQL Server on `DESKTOP-DM1FIK6` (or update `appsettings.Development.json`)
- .NET 8 SDK installed
- App running on `https://localhost:5001`

### 2. Run the App
```bash
cd CareConnect
dotnet run --environment Development
```
The app auto-seeds the database on first run (creates tables, admin user, roles).

### 3. Load Demo Data
Run the seed SQL against your database:
```sql
-- In SSMS or Azure Data Studio:
-- Open: Samples/DemoSeed.sql
-- Execute against: CareConnectDB
```
This creates **Riverside Community Hospital (RCH)** with 8 channels.

### 4. Login
- URL: `https://localhost:5001`
- Email: `admin@careconnect.com`
- Password: `Admin@12345`

---

## HL7 Sample Messages

All samples use patient **John Michael Smith** (MRN: MRN100245) at Riverside Community Hospital.

| File | Type | Description |
|------|------|-------------|
| `ADT_A01_Admit.hl7` | ADT^A01 | Inpatient admission — STEMI |
| `DFT_P03_Charge.hl7` | DFT^P03 | Charge posting (EKG, Cardiac Cath, ED) |
| `SIU_S12_Schedule.hl7` | SIU^S12 | Cardiology follow-up appointment |
| `MFN_M02_Staff.hl7` | MFN^M02 | Cardiologist staff master record |
| `ORM_O01_Order.hl7` | ORM^O01 | CBC, CMP, Myoglobin orders (STAT) |
| `ORU_R01_Results.hl7` | ORU^R01 | CBC + Troponin I results (CRITICAL) |
| `BAR_P01_Billing.hl7` | BAR^P01 | Billing account with PCI procedure |
| `OML_O21_LabOrder.hl7` | OML^O21 | Lab specimen orders with specimen info |

---

## Demo Channels (pre-seeded)

Each channel listens on its own inbound port and delivers to the local echo server:

| Channel | Inbound Port | Destination |
|---------|-------------|-------------|
| ADT Admit/Discharge | 6661 | http://localhost:5999/echo |
| DFT Charge Posting | 6662 | http://localhost:5999/echo |
| SIU Scheduling | 6663 | http://localhost:5999/echo |
| MFN Staff Master | 6664 | http://localhost:5999/echo |
| ORM Lab Orders | 6665 | http://localhost:5999/echo |
| ORU Lab Results | 6666 | http://localhost:5999/echo |
| BAR Billing Account | 6667 | http://localhost:5999/echo |
| OML Lab Specimen | 6668 | http://localhost:5999/echo |

---

## Sending a Test Message (PowerShell)

```powershell
# Send ADT A01 to the ADT channel
$hl7 = Get-Content .\Samples\HL7\ADT_A01_Admit.hl7 -Raw
$body = [System.Text.Encoding]::UTF8.GetBytes($hl7)
Invoke-WebRequest -Uri "http://localhost:6661" -Method POST -Body $body -ContentType "text/plain"
```

Or paste the HL7 content directly in the **Test Message** panel inside the CareConnect UI.

---

## Local Echo Server Endpoints

The echo server runs on `http://localhost:5999` while the app is running:

| Endpoint | Behavior |
|----------|----------|
| `POST /echo` | Always returns HTTP 200 (success) |
| `POST /fail/503` | Returns HTTP 503 Service Unavailable |
| `POST /fail/500` | Returns HTTP 500 Internal Server Error |
| `POST /flaky/3` | Fails 3 times, then succeeds (tests retry logic) |
| `POST /slow/5000` | Delays 5 seconds (tests timeout handling) |
| `POST /random/50` | 50% chance of failure (chaos testing) |
| `GET /health` | Health check |
| `GET /history` | Last 50 messages received (JSON) |
| `GET /` | Help page with all endpoints |

---

## Output Formats

All 8 channels are pre-configured for **FHIR R4** output.  
You can change `OutputFormat` per channel to: `FHIRR4`, `JSON`, `XML`, `HL7v2`, `SQL`

---

## Production Configuration

Before deploying to production:
1. Update `appsettings.Production.json` — replace `<PROD_SQL_SERVER>`, `<PROD_SMTP_HOST>`, etc.
2. Set environment: `ASPNETCORE_ENVIRONMENT=Production`
3. Production domain: `https://careconnect.abhiramsoft.com`
4. Run `Samples/DemoSeed.sql` against production DB to load RCH demo client

---

*CareConnect — HL7/FHIR Healthcare Interoperability Platform*  
*Abhi Ram Software Solutions Private Limited*
