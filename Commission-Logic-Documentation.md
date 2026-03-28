# Commission Logic Documentation — LCS HRM
### Old Manual System vs New Automated System — Complete Technical Reference
> **Tayyar Kiya Gaya**: March 2026 | **Lead Kay Liye**: Full Technical Briefing
> **Project**: LCS_HR_MVC (ASP.NET Core 8, Dapper, MySQL)

---

## FEHRIST (Table of Contents)

1. [Commission System Ka Overview](#1-commission-system-ka-overview)
2. [Server & Database Architecture](#2-server--database-architecture)
3. [Commission Period — Hardcoded Date Window](#3-commission-period--hardcoded-date-window)
4. [Commission Execution Order — Wajah Aur Logic](#4-commission-execution-order--wajah-aur-logic)
5. [Step 1 — Cash Commission](#5-step-1--cash-commission)
6. [Step 2 — COD Commission](#6-step-2--cod-commission)
7. [Step 3 — OverLand Commission](#7-step-3--overland-commission)
8. [Step 4 — Return COD Commission](#8-step-4--return-cod-commission)
9. [Step 5 — Commission Process (Master Aggregation)](#9-step-5--commission-process-master-aggregation)
10. [Old System Kay Hardcoded Values — Complete List](#10-old-system-kay-hardcoded-values--complete-list)
11. [New Automation Ka Architecture](#11-new-automation-ka-architecture)
12. [New Automation Kay Hardcoded Values](#12-new-automation-kay-hardcoded-values)
13. [Old vs New — Side-by-Side Comparison](#13-old-vs-new--side-by-side-comparison)
14. [Packages Aur Technologies Used](#14-packages-aur-technologies-used)
15. [All Tables — Server-wise Complete List](#15-all-tables--server-wise-complete-list)

---

## 1. Commission System Ka Overview

LCS HRM mein courier employees (drivers/couriers) ko har mahine commission milti hai. Yeh commission alag alag types ki hoti hai:

| # | Commission Type | Kya Hai |
|---|----------------|---------|
| 1 | **Cash Commission** | Cash-on-delivery nahi, balki cash-based shipment deliveries ki commission |
| 2 | **COD Commission** | Cash-on-Delivery shipments ki commission — courier ne COD collect kiya |
| 3 | **OverLand Commission** | Overland express / RBI (Road-Based Intercity) deliveries ki commission |
| 4 | **Return COD Commission** | Jo COD shipments return ho gayi unki commission |
| 5 | **Commission Process (Master)** | Upar ki sabhi 4 commissions ko aggregate karke final employee-wise record banata hai |

### OLD SYSTEM mein kya hota tha:
- Payroll team manually har screen kholti thi
- Pehle zone select karo, phir city select karo, phir year/month select karo
- "Process" button click karo
- 190 cities × 5 commission types = **950 manual operations har mahine**
- Ek city process hone mein 2–5 minute lagte the
- Total time: **30–80 ghante manual kaam har mahine**

### NEW AUTOMATION mein kya hota hai:
- Ek button click ya automatic 26 tarikh ko 1 AM par
- System khud 190 cities × 5 commission types process karta hai
- Real-time dashboard par progress track hoti hai
- Failures automatic retry hote hain
- Pehle jo complete ho chuki hain wo dobara process nahi hoti

---

## 2. Server & Database Architecture

```
┌─────────────────────────────────────────────────────────────────────────┐
│                    LCS HRM — Database Servers Map                       │
├──────────────────┬──────────────────────┬────────────────────────────── ┤
│  Connection Name │  Server IP           │  Database Name                │
├──────────────────┼──────────────────────┼───────────────────────────────┤
│  DefaultConnection│  172.16.0.10 (HR)   │  lcs_hr     (Primary HR DB)  │
│  MIS             │  172.16.0.7  (MIS)  │  lcs_db     (MIS Operations)  │
│  LHR_Billing     │  172.16.0.6  (BIL)  │  lcs_billing (Billing Data)   │
│  Central_OPS     │  172.16.0.18 (OPS)  │  lcs_db     (OPS Operations)  │
│  Central_OPSNew  │  172.16.0.18 (OPS)  │  cod_payment_receive          │
└──────────────────┴──────────────────────┴───────────────────────────────┘
```

### Kaun sa Commission Kaun se Server Use Karta Hai:

| Commission | Primary (lcs_hr) | External Server 1 | External Server 2 |
|------------|-----------------|-------------------|-------------------|
| Cash Commission | ✅ Save results | LHR_Billing (172.16.0.6) — cash source | Central_OPS (172.16.0.18) — VAS source |
| COD Commission | ✅ Save results | Central_OPS (172.16.0.18) — arrival data | Central_OPSNew (172.16.0.18) — deposit data |
| OverLand Commission | ✅ Save results | MIS (172.16.0.7) — OLE + RBI source | — |
| Return COD Commission | ✅ Save results | Central_OPS (172.16.0.18) — return arrival | — |
| Commission Process (Master) | ✅ Read + Write | — | — (sirf lcs_hr padta hai) |

> **Ahem Nuqta**: Commission Process (Master / Step 5) kisi external server se data nahi padta. Woh sirf `lcs_hr` ki tables padta hai jo Steps 1-4 ne fill ki hain. Yahi wajah hai Step 5 sab se aakhir mein run hota hai.

---

## 3. Commission Period — Hardcoded Date Window

```csharp
// PayrollService.Commission.cs mein yeh constants defined hain:
private const int CommissionStartDay = 21;   // Period 21 tarikh se shuru
private const int CommissionEndDay   = 20;   // Period 20 tarikh par khatam
private const int CommissionStartDiff = -1;  // Pichle mahine ka 21
```

### Iska Matlab — Misaal Kay Sath:

Agar **Month = February 2026** process karna hai:

```
Start Date = new DateTime(2026, 2, 21).AddMonths(-1)  →  21 January 2026
End Date   = new DateTime(2026, 2, 20)               →  20 February 2026
```

**Yani commission period hai: 21 January — 20 February 2026**

### Kyun Yeh Logic Hai:
- Mahine ki payment 26 tarikh ko hoti hai
- Isliye data cut-off 20 tarikh ko hoti hai
- 21 pichle mahine ki tarikh se shuru — taake poora month cover ho
- Yeh OLD system ka original business rule tha jo NEW automation mein bhi wohi rakha gaya hai

### Guard Condition (Hardcoded):
```csharp
if (new DateTime(year, month, CommissionEndDay) > DateTime.Now)
    throw new ArgumentException("Process Can not run on current working Month");
```
Matlab: **Current chalta hua mahina process nahi hoga** — sirf pichle mahine ki commission process hogi.

---

## 4. Commission Execution Order — Wajah Aur Logic

```
CITY XYZ
    │
    ├─── Step 1: Cash Commission ──────────────────────► hr_cash_consignments
    │                                                    hr_vas_incentive_detail
    │
    ├─── Step 2: COD Commission ──────────────────────► hr_cod_consignments
    │                                                    hr_all_cod_consignment
    │                                                    cod_returnshipments
    │                                                    hr_codcommission
    │
    ├─── Step 3: OverLand Commission ─────────────────► hr_olecommission
    │                                                    hr_rbi_incentive_detail
    │                                                    hr_olecommissionprocess
    │
    ├─── Step 4: Return COD Commission ───────────────► hr_codreturn_consignments
    │                                                    hr_codreturncommission
    │                                                    hr_codreturncommissionprocess
    │
    └─── Step 5: Commission Process (Master) ─────────► hr_commissionprocess
                 ↑ READS Steps 1-4 ki tables            (Final Aggregated Output)
```

### Yeh Order Kyun Zaroori Hai:

**Steps 1, 2, 3, 4** — yeh sab ek doosre se mustaqil (independent) hain. Yeh seedha external servers se data laate hain aur `lcs_hr` mein likhte hain.

**Step 5 (Commission Process / Master)** — yeh **dependencies** rakha hai:
- `hr_cash_consignments` → Step 1 ne fill kiya
- `hr_codcommission` → Step 2 ne fill kiya
- `hr_olecommissionprocess` → Step 3 ne fill kiya
- `hr_codreturncommissionprocess` → Step 4 ne fill kiya

**Agar Step 5 pehle chalao** to yeh tables khali hongi aur har courier ki commission zero aayegi. Isliye **Step 5 hamesha sab ke baad** run karta hai.

OLD system mein yeh order insaan (payroll team) manually maintain karta tha. **NEW automation mein yeh order code mein lock hai:**

```csharp
// CommissionAutomationService.cs
private static readonly string[] CommissionTypes =
{
    "CashCommission",       // Step 1 — pehle
    "CodCommission",        // Step 2
    "OverLandCommission",   // Step 3
    "ReturnCodCommission",  // Step 4
    "CommissionProcess"     // Step 5 — hamesha aakhir mein
};
```

---

## 5. Step 1 — Cash Commission

### File: `Services/PayrollService.CashCommission.cs`

### Kya Karta Hai:
Cash-based shipment deliveries ki commission calculate aur save karta hai. Iske do parts hain:
1. **Cash Consignments** — billing data se cash deliveries
2. **VAS (Value Added Services)** — Central_OPS se VAS commissions

### Data Flow:

```
LHR_Billing Server (172.16.0.6)          Central_OPS Server (172.16.0.18)
lcs_billing database                      lcs_db database
    │                                          │
    │  LoadCashCommissionSourceRowsAsync()      │  LoadCashVasCommissionSourceRowsAsync()
    │  (21st prev month – 20th curr month)      │  (same date range)
    │                                          │
    └──────────────┬───────────────────────────┘
                   │
                   ▼
          lcs_hr @ 172.16.0.10
    ┌──────────────────────────────────────────┐
    │  hr_cash_consignments                    │  (cash delivery records)
    │  hr_vas_incentive_detail                 │  (VAS service records)
    │  hr_acknowledgment (ScreenID=1)          │  (audit log)
    └──────────────────────────────────────────┘
```

### Tables Aur Joins — Cash Commission:

| Table | Server | Database | Role | Join Basis |
|-------|--------|----------|------|------------|
| `hr_city` | 172.16.0.10 | lcs_hr | City → station_id mapping | `hr_city.Code = @CityCode` |
| `hr_locationmapping` | 172.16.0.10 | lcs_hr | station_id → BillingCityId mapping | `lm.GlLocationId IN (SELECT LocationID FROM locations WHERE BILLINGCITYID = city.station_id)` |
| `lcs_setup.locations` | 172.16.0.10 | lcs_setup | Location master (cross-DB join) | `l.BILLINGCITYID = hr_city.station_id` |
| `hr_cash_consignments` | 172.16.0.10 | lcs_hr | Output: cash commission rows | Station_id filter |
| `hr_vas_incentive_detail` | 172.16.0.10 | lcs_hr | Output: VAS commission rows | Station_id filter |
| `hr_acknowledgment` | 172.16.0.10 | lcs_hr | Audit: process log | ScreenID=1 |

### Joins Ki Wajah:
1. **CityCode → station_id**: `hr_city` table se — kyunki billing data mein station_id use hoti hai, city code nahi
2. **station_id → LocationID**: `hr_locationmapping` + `lcs_setup.locations` — taake city ka billing ID identify ho sake
3. **Duplicate check**: Agar station ke liye pehle se data hai to error throw karo — dobara process na ho

### Transaction Strategy:
- Cash rows aur VAS rows **alag alag transactions** mein save hote hain
- Dono mein se agar koi fail ho to sirf woh transaction rollback hota hai

### OLD System mein User Kya Karta Tha:
1. `/Transaction/SalaryProcess/CashCommission` page kholna
2. Zone → City → Year → Month select karna
3. "Billing Status" checkbox tick karna
4. "Process" click karna
5. Success/error message padhna

### NEW Automation mein Kya Hota Hai:
```csharp
var model = new CashCommissionViewModel
{
    Year = year,
    Month = month,
    CityCode = cityCode,
    BillingStatus = true   // ← Hardcoded TRUE (old mein user manually tick karta tha)
};
var result = await _payrollService.ProcessCashCommissionAsync(model, "AUTOMATION");
```

---

## 6. Step 2 — COD Commission

### File: `Services/PayrollService.CodCommission.cs`

### Kya Karta Hai:
Cash-on-Delivery deliveries ki commission calculate karta hai. Courier ne COD amount collect kiya — kitne din mein kiya, uski base par commission calculate hoti hai.

### Data Flow:

```
Central_OPS Server (172.16.0.18)         Central_OPSNew Server (172.16.0.18)
lcs_db database                           cod_payment_receive database
    │                                          │
    │  arival table                            │  Deposit/payment dates
    │  (COUR_DATE between dates)               │
    │  cod_ranges, cod_download                │
    └──────────────┬───────────────────────────┘
                   │
                   ▼
          lcs_hr @ 172.16.0.10
    ┌──────────────────────────────────────────────────────┐
    │  hr_cod_consignments   (per-courier COD records)     │
    │  hr_all_cod_consignment (all activity log)           │
    │  cod_returnshipments   (return tracking)             │
    │  hr_codcommission      (grouped commission)          │
    └──────────────────────────────────────────────────────┘
```

### Tables Aur Joins — COD Commission:

| Table | Server | Database | Role | Join Basis |
|-------|--------|----------|------|------------|
| `hr_city` | 172.16.0.10 | lcs_hr | CityCode → station_id | `hr_city.Code = @CityCode` |
| `hr_locationmapping` | 172.16.0.10 | lcs_hr | station_id resolution | `GlLocationId IN (SELECT LocationID WHERE BILLINGCITYID = station_id)` |
| `lcs_setup.locations` | 172.16.0.10 | lcs_setup | Location master | `BILLINGCITYID = station_id` |
| `lcs_db.arival` | 172.16.0.18 | lcs_db | Source: delivery data | `ARVL_DEST IN @stationIds AND COUR_DATE BETWEEN dates` |
| `lcs_db.cod_ranges` | 172.16.0.18 | lcs_db | Verify CN is COD range | `a.shart_CN BETWEEN r.start_range AND r.end_range` |
| `lcs_db.cod_download` | 172.16.0.18 | lcs_db | COD booking details | `shart_cn = cod.short_cn` |
| `cod_payment_receive.*` | 172.16.0.18 | cod_payment_receive | Payment/deposit dates | CN number join |
| `hr_cod_consignments` | 172.16.0.10 | lcs_hr | Output: COD records | — |
| `hr_all_cod_consignment` | 172.16.0.10 | lcs_hr | Output: activity log | — |
| `cod_returnshipments` | 172.16.0.10 | lcs_hr | Output: return tracking | — |
| `hr_codcommission` | 172.16.0.10 | lcs_hr | Output: grouped commission | — |

### Joins Ki Wajah:
1. **arival + cod_ranges**: Confirm karna ke yeh CN COD range mein hai (cod_ranges table mein start_range aur end_range hai)
2. **arival + cod_download**: Booking details (client, company, brand) lena
3. **DateDif Calculation**:
   - Prepaid shipment: `DATEDIFF(Delivery_date, COUR_DATE)` — courier date se delivery date
   - COD shipment: `DATEDIFF(cr_entry_date, Delivery_date)` — delivery se payment entry

### OLD System Hardcoded Value — Excluded Client IDs:
```sql
-- PayrollService.CodCommission.cs mein hardcoded hai
AND cod.client_id NOT IN (
    49676, 545237, 545238, 567515, 21298, 21314,
    554908, 90883, 545238, 229699,
    49676, 545237, 545238, 567515, 21298, 21314,
    554908, 90883, 545238, 229699  -- (list duplicate hai, same values dobara)
)
```
Yeh clients commission calculation se exclude hain — business rule jo old project se same aaya hai.

### OLD System mein User Kya Karta Tha:
1. `/Transaction/SalaryProcess/CodCommission` page kholna
2. Zone → City → Year → Month select karna
3. Process click karna

### NEW Automation:
```csharp
var model = new CodCommissionViewModel
{
    Year = year,
    Month = month,
    CityCode = cityCode
    // BillingStatus nahi — COD mein yeh field nahi hai
};
```

---

## 7. Step 3 — OverLand Commission

### File: `Services/PayrollService.OverLandCommission.cs`

### Kya Karta Hai:
Overland express aur RBI (Road-Based Incentive) deliveries ki commission. Iske **do alag data sources** hain:
1. **OLE (OverLand Express)** — overland routes ki deliveries
2. **RBI (Road-Based Incentive)** — intercity road deliveries ka incentive

### Data Flow:

```
MIS Server (172.16.0.7)
lcs_db database
    │
    ├── LoadOverLandSourceRowsAsync()    → OLE raw data
    └── LoadOverLandRbiSourceRowsAsync() → RBI incentive data
                   │
                   ▼
          lcs_hr @ 172.16.0.10
    ┌──────────────────────────────────────────────────────┐
    │  hr_olecommission        (OLE raw grouped rows)      │
    │  hr_rbi_incentive_detail (RBI incentive rows)        │
    │  hr_olecommissionprocess (final process output)      │
    │  hr_acknowledgment (ScreenID implicitly logged)      │
    └──────────────────────────────────────────────────────┘
```

### 5 Sub-types — OverLand Process Passes:

| Pass | RateIDs | Description |
|------|---------|-------------|
| OPS Staff | 2, 3, 4 | Operations staff deliveries |
| OLE Leopards | 1, 5 | Leopards courier overland |
| Express Booking INTL | 8 | International express booking |
| RBI Credits | 84–95 | Road-based incentive (12 rate tiers) |
| Delivery Credit | 11, 12 | General delivery credit |

```csharp
// Yeh RateIDs hardcoded hain OverLand mein:
private static readonly int[] OverLandProcessRateIds =
{ 1, 2, 3, 4, 5, 8, 11, 12, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95 };
```

### Tables Aur Joins — OverLand Commission:

| Table | Server | Database | Role | Join Basis |
|-------|--------|----------|------|------------|
| `hr_city` | 172.16.0.10 | lcs_hr | CityCode → station_id | `Code = @CityCode` |
| `hr_locationmapping` | 172.16.0.10 | lcs_hr | station_id → LocationId | `BStationId IN @stations` |
| `lcs_setup.locations` | 172.16.0.10 | lcs_setup | Location master (type filter) | `LocationTypeID NOT IN (1,8,7,2,9,3,11,10)` |
| `lcs_hr.hr_city` | 172.16.0.10 | lcs_hr | City station lookup | `l.CityID = hr_c.station_id` |
| `hr_employeeroutecode` | 172.16.0.10 | lcs_hr | Courier → Employee mapping | `RouteCode = courier_id AND ToDate IS NULL` |
| `hr_routecodes_hdr` | 172.16.0.10 | lcs_hr | Porter commission flag | `RouteCode JOIN CityCode` |
| MIS tables (lcs_db) | 172.16.0.7 | lcs_db | Source OLE + RBI data | station_id, date range |
| `hr_olecommission` | 172.16.0.10 | lcs_hr | Output: raw OLE rows | — |
| `hr_rbi_incentive_detail` | 172.16.0.10 | lcs_hr | Output: RBI rows | — |
| `hr_olecommissionprocess` | 172.16.0.10 | lcs_hr | Output: final process | LocationId, RateID |
| `hr_employeelocationdetails` | 172.16.0.10 | lcs_hr | Employee current location | `emp_no + ToDate IS NULL` |
| `hr_employeepersonaldetail` | 172.16.0.10 | lcs_hr | Employee master | emp_no join |

### Location Type Exclusions — Hardcoded:
```csharp
// lcs_setup.locations join mein yeh location types skip kiye jate hain:
AND l.LocationTypeID NOT IN (1, 8, 7, 2, 9, 3, 11, 10)
// Yeh business hubs ya non-courier location types hain
```

### OLD System mein User Kya Karta Tha:
1. `/Transaction/SalaryProcess/OverLandCommission` page
2. Zone → City → Year → Month select
3. "Billing Status" + "Attendance Status" checkboxes tick
4. Process click

### NEW Automation:
```csharp
var model = new OverLandCommissionViewModel
{
    Year = year,
    Month = month,
    CityCode = cityCode,
    BillingStatus = true,      // ← Hardcoded
    AttendanceStatus = true    // ← Hardcoded
};
```

---

## 8. Step 4 — Return COD Commission

### File: `Services/PayrollService.ReturnCodCommission.cs`

### Kya Karta Hai:
Jo COD shipments return ho gayi (courier ne deliver nahi ki, wapas aa gayi) un par commission calculate karta hai. Source data `Central_OPS` server ki `lcs_db.arival` table se aata hai, jahan status `'DS', 'DR', 'DW'` hoti hai.

### Data Flow:

```
Central_OPS Server (172.16.0.18)
lcs_db database
    │
    │  lcs_db.arival       (status IN 'DS','DR','DW')
    │  lcs_db.city         (hub name)
    │  lcs_db.cod_ranges   (CN is COD)
    │  lcs_db.cod_download (booking details)
    │  lcs_setup.locations (location mapping)
    │  lcs_hr.hr_city      (city mapping)
    │  lcs_hr.hr_employeeroutecode (courier → employee)
    │  lcs_hr.couriercodetype (courier type)
    │  lcs_hr.hr_commissionpolicy (rates)
    │
    │  Complex CTE query with:
    │  - ROW_NUMBER() OVER (PARTITION BY CN_NUMBER ORDER BY COUR_DATE DESC)
    │  - Sab se latest entry per CN number lena
    │
    ▼
    lcs_hr @ 172.16.0.10
    ┌──────────────────────────────────────────────────────────┐
    │  hr_codreturn_consignments  (individual CN records)      │
    │  hr_codreturncommission     (courier-grouped commission) │
    │  hr_codreturncommissionprocess (location-level process)  │
    │  hr_acknowledgment (ScreenID=2)                          │
    └──────────────────────────────────────────────────────────┘
```

### Tables Aur Joins — Return COD Commission:

| Table | Server | Database | Role | Join Basis |
|-------|--------|----------|------|------------|
| `hr_city` | 172.16.0.10 | lcs_hr | CityCode → station_id | `Code = @CityCode` |
| `hr_locationmapping` | 172.16.0.10 | lcs_hr | BStationId → GlLocationId | `BStationId IN @stationIds` |
| `lcs_setup.locations` | 172.16.0.10 | lcs_setup | BILLINGCITYID lookup | `BILLINGCITYID = station_id` |
| `lcs_db.arival` | 172.16.0.18 | lcs_db | Source: return deliveries | `ARVL_DEST IN @Stations AND COUR_DATE BETWEEN dates AND STATUS IN ('DS','DR','DW')` |
| `lcs_db.city` | 172.16.0.18 | lcs_db | Hub name | `CITY_ID = ARVL_DEST` |
| `lcs_db.cod_ranges` | 172.16.0.18 | lcs_db | COD CN validation | `shart_CN BETWEEN start_range AND end_range` |
| `lcs_db.cod_download` | 172.16.0.18 | lcs_db | Booking/client info | `shart_cn = short_cn AND client_id NOT IN (excluded)` |
| `lcs_hr.hr_employeeroutecode` | 172.16.0.18* | lcs_hr | Courier → employee | `COURIER_ID = routecode AND ToDate IS NULL AND CodeType NOT IN (10,11)` |
| `lcs_hr.couriercodetype` | 172.16.0.18* | lcs_hr | Courier type name | `CodeType = id` |
| `hr_commissionpolicy` | 172.16.0.10 | lcs_hr | Rate lookup | `RateID = calculated_rate` |
| `hr_codreturncommission` | 172.16.0.10 | lcs_hr | Intermediate: grouped | — |
| `hr_employeeroutecode` | 172.16.0.10 | lcs_hr | Process pass: route lookup | `RouteCode = courier AND ToDate IS NULL` |
| `hr_employeepersonaldetail` | 172.16.0.10 | lcs_hr | Employee personal | `EMP_NO = emp_no` |
| `hr_employeelocationdetails` | 172.16.0.10 | lcs_hr | Current location | `Emp_No + ToDate IS NULL` |
| `lcs_setup.locations` | 172.16.0.10 | lcs_setup | Location name | `LocationID = LocationId` |
| `hr_codreturn_consignments` | 172.16.0.10 | lcs_hr | Output: CN-level records | — |
| `hr_codreturncommissionprocess` | 172.16.0.10 | lcs_hr | Output: process rows | — |
| `hr_acknowledgment` | 172.16.0.10 | lcs_hr | Audit log | ScreenID=2 |

> *Note: Central_OPS query mein cross-database joins hain — `lcs_hr` tables bhi Central_OPS connection se access hoti hain via network cross-DB query*

### Rate Tier Logic — Hardcoded:

```sql
-- Return COD Commission Rate Tiers (hardcoded in query):
CASE
    WHEN CodeTypeId IN (3, 4) THEN 103     -- Special courier type
    WHEN CN_Count <= 3000     THEN 100     -- Tier 1: up to 3000 CNs
    WHEN CN_Count <= 10000    THEN 101     -- Tier 2: up to 10000 CNs
    ELSE                           102     -- Tier 3: above 10000 CNs
END AS RateID
-- RateID 104 = OpsInc (Operations Incentive) — alag se load hoti hai
```

### CTE Logic — ROW_NUMBER():
```sql
-- Ek CN NUMBER kay multiple entries ho sakti hain — sirf latest wali chahiye
ROW_NUMBER() OVER (PARTITION BY a.CN_NUMBER ORDER BY a.COUR_DATE DESC) AS rn
-- Phir: WHERE rn = 1 — sirf latest record per CN
```
**Wajah**: Agar ek shipment pehle return hui aur phir dobara attempt hua to multiple rows banti hain. Sirf aakhri (latest) row commission calculation mein use hoti hai.

### OLD System mein User Kya Karta Tha:
1. `/Transaction/SalaryProcess/ReturnCodCommission` page
2. Zone → City → Year → Month
3. Billing Status checkbox
4. Process click

### NEW Automation:
```csharp
var model = new ReturnCodCommissionViewModel
{
    Year = year,
    Month = month,
    CityCode = cityCode,
    BillingStatus = true   // ← Hardcoded TRUE
};
```

### Integrity Verification (Preview mein):
```csharp
// Process kay baad verify karta hai ke rows same hain
baseline.ConsignmentRows == current.ConsignmentRows
&& baseline.CommissionRows == current.CommissionRows
&& baseline.ProcessRows == current.ProcessRows
&& baseline.ProcessAmountTotal == current.ProcessAmountTotal
```

---

## 9. Step 5 — Commission Process (Master Aggregation)

### File: `Services/PayrollService.Commission.cs`

### Kya Karta Hai:
Yeh sabse important step hai. Steps 1–4 ki sabhi commission data ko **per-courier/employee aggregate** karke ek single record banata hai `hr_commissionprocess` table mein.

### Dependencies:

```
hr_cash_consignments       ──►┐
hr_vas_incentive_detail    ──►│
hr_codcommission           ──►│ Commission Process (Master)
hr_olecommissionprocess    ──►│ → hr_commissionprocess
hr_codreturncommissionprocess►│   (final employee-wise record)
hr_comm_insentives (rates) ──►│
hr_commissionpolicy (rates)──►┘
```

### Tables Aur Joins — Commission Process:

| Table | Server | Database | Role | Join Basis |
|-------|--------|----------|------|------------|
| `hr_city` | 172.16.0.10 | lcs_hr | station_id lookup | `Code = @CityCode` |
| `hr_locationmapping` | 172.16.0.10 | lcs_hr | Location IDs | `GlLocationId IN (LocationID WHERE BILLINGCITYID = station_id)` |
| `lcs_setup.locations` | 172.16.0.10 | lcs_setup | Location master | `BILLINGCITYID = station_id` |
| `hr_employeeroutecode` | 172.16.0.10 | lcs_hr | Courier list for city | `citycode = @CityCode AND CodeType NOT IN (3,10,11) AND salary_date BETWEEN fromdate AND todate` |
| `hr_routecodes_hdr` | 172.16.0.10 | lcs_hr | Porter commission flag | `RouteCode + CityCode` |
| `hr_comm_insentives` | 172.16.0.10 | lcs_hr | Legacy rates (DataTable) | `SELECT * FROM hr_comm_insentives` |
| `hr_commissionpolicy` | 172.16.0.10 | lcs_hr | New rates | `RateID, Type, Rate, RateType, IsPercent WHERE IsDeleted=0` |
| `lcs.city` | 172.16.0.10 | lcs | Overland zone info | `CITY_ID = @StationId` |
| `lcs.zone_color` | 172.16.0.10 | lcs | Overnight zone | `city_id = ZONE_ID` |
| `hr_commissionprocess` | 172.16.0.10 | lcs_hr | OUTPUT: final aggregated | DELETE + INSERT per city |
| `hr_acknowledgment` | 172.16.0.10 | lcs_hr | Audit log | ScreenID=3 |

### 50+ Commission Columns — Master Record:

Har courier kay liye ek row banti hai jisme yeh saari columns hain:

```
DOM_CREDIT, LOCAL_CREDIT, LOCAL_DLD, DomesticDelivery,
INTL_CREDIT, COD, YB1KG, YB2KG, YB5KG, YB10KG, YB15KG, YB25KG,
FLAYER, DETAIN, OVERLAND, LOVELINE, MOFA_OTO, MOFA_OTD,
Insurance_Com, AllInOne, DocumnetCare, MTD, VAS,
IntlDox, IntlEconomy, IntlParcel, ONUpto1kg, ONAbove1kg,
ONUpto1kgRetailCOD, ONAbove1kgRetailCOD, EconomyRetail,
YB1KGRetail, YB2KGRetail, YB5KGRetail, YB10KGRetail, YB15KGRetail, YB25KGRetail,
MyCollect, Attestation, Credit_Debit_Card, ECommerce_Zero_COD...
```

Har column ek commission type ka sum hai jo `BuildCommissionSourceDataSet()` method calculate karta hai.

### OLD System mein User Kya Karta Tha:
1. `/Transaction/SalaryProcess/CommissionProcess` page
2. Zone → City → Year → Month
3. Tin checkboxes: "Billing Status", "Attendance Status", "All Commission Types Processed"
4. Process click

### NEW Automation:
```csharp
var model = new CommissionProcessViewModel
{
    Year = year,
    Month = month,
    CityCode = cityCode,
    BillingStatusConfirmed = true,          // ← Hardcoded TRUE
    AttendanceStatusConfirmed = true,       // ← Hardcoded TRUE
    AllCommissionTypesConfirmed = true      // ← Hardcoded TRUE
};
var (success, message) = await _payrollService.ProcessCommissionAsync(model, "AUTOMATION");
```

### DELETE + INSERT Strategy:
```csharp
// Pehle delete karo, phir fresh insert:
await DeleteCommissionRecordsAsync(connection, transaction, year, month, cityCode);
// Phir naye rows insert karo
```
Matlab: **yeh idempotent hai** — dobara chalane par purana data replace ho jata hai.

---

## 10. Old System Kay Hardcoded Values — Complete List

### A. Commission Period Constants
```csharp
CommissionStartDay = 21   // Pichle mahine ka 21
CommissionEndDay   = 20   // Isi mahine ka 20
CommissionStartDiff = -1  // -1 month add karo start ke liye
```

### B. COD Excluded Client IDs (hardcoded in SQL query)
```
49676, 545237, 545238, 567515, 21298, 21314, 554908, 90883, 229699
```
Yeh clients COD commission se always exclude hain — unka COD data commission calculation mein count nahi hota.

### C. OverLand Rate IDs (hardcoded array)
```csharp
{ 1, 2, 3, 4, 5, 8, 11, 12, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95 }
```

### D. Return COD Rate Tiers (hardcoded thresholds)
```
RateID 100: CN_Count <= 3000
RateID 101: CN_Count <= 10000
RateID 102: CN_Count > 10000
RateID 103: CodeTypeId IN (3, 4)  — special courier types
RateID 104: OpsIncentive
```

### E. Location Type Exclusions (OverLand)
```sql
LocationTypeID NOT IN (1, 8, 7, 2, 9, 3, 11, 10)
-- Yeh non-courier location types skip honge
```

### F. Courier Code Type Exclusions (multiple commissions mein)
```sql
CodeType NOT IN (3, 10, 11)  -- Commission Process
CodeType NOT IN (10, 11)     -- Return COD aur OverLand process pass
```

### G. Return COD Delivery Statuses
```sql
STATUS IN ('DS', 'DR', 'DW')
-- DS = Delivered Standard
-- DR = Delivered Return
-- DW = Delivered to Warehouse
```

### H. Acknowledgment ScreenIDs (hardcoded)
```
ScreenID = 1 → Cash Commission log
ScreenID = 2 → Return COD Commission log
ScreenID = 3 → Commission Process (Master) log
```

### I. Future Date Guard
```csharp
if (CommissionEndDate > DateTime.Now)
    throw "Process Can not run on current working Month"
```

### J. Duplicate Process Guard
```csharp
// Har commission check karta hai:
SELECT COUNT(*) FROM [commission_table] WHERE Year=@Year AND Month=@Month AND Station/City=@x
if (existingRows > 0) throw "Commission Already Processed."
```

### K. Month-Close Guard
```csharp
// Previous month close hona chahiye, current month close nahi hona chahiye:
PreviousMonth closed = true   ← required
CurrentMonth closed = false   ← required, else throw error
```

### L. Batch Insert Size (Cash Commission)
```csharp
foreach (CashCommissionSourceRow[] batch in sourceRows.Chunk(1000))
// 1000 rows per batch insert
```

---

## 11. New Automation Ka Architecture

### Overview:

```
User / Hangfire Scheduler
         │
         ▼
CommissionAutomationService.StartAutomationAsync()
         │
         ├── Check hr_commission_automation_log (existing entries?)
         │
         ├── [Fresh Run]:
         │     SELECT all cities FROM hr_city (190 cities)
         │     INSERT 190 × 5 = 950 Pending log entries
         │
         ├── [Resume Run]:
         │     Reset failed/running (retryCount < 3) → Pending
         │     Completed entries → skip (no change)
         │
         └── Enqueue Hangfire Background Job
                    │
                    ▼
         CommissionAutomationService.ExecuteAutomationJobAsync()
                    │
                    ├── Loop: Each City (ordered by name)
                    │     └── Loop: Each CommissionType (fixed order)
                    │           │
                    │           ├── Status = Completed? → SKIP
                    │           ├── RetryCount >= 3? → SKIP (permanent fail)
                    │           │
                    │           └── ExecuteSingleCommissionWithRetryAsync()
                    │                   │
                    │                   ├── DB Update: status='Running'
                    │                   ├── SignalR Broadcast
                    │                   ├── Call PayrollService method
                    │                   │
                    │                   ├── [Success]:
                    │                   │     DB Update: status='Completed', pct=100
                    │                   │     SignalR Broadcast
                    │                   │
                    │                   └── [Failure]:
                    │                         attempt++
                    │                         if attempt < 3:
                    │                           DB: status='Pending', retry_count=attempt
                    │                           Wait: 5s × attempt (exponential backoff)
                    │                           Retry
                    │                         else:
                    │                           DB: status='Failed', error_message saved
                    │                           SignalR Broadcast (Failed)
                    │                           CONTINUE to next — pipeline nahi rukta
```

### Database Table: `hr_commission_automation_log`

```sql
CREATE TABLE hr_commission_automation_log (
    id               INT AUTO_INCREMENT PRIMARY KEY,
    job_run_id       VARCHAR(50)  NOT NULL,        -- Unique run identifier (GUID-based)
    year             SMALLINT     NOT NULL,
    month            TINYINT      NOT NULL,
    commission_type  VARCHAR(50)  NOT NULL,         -- CashCommission | CodCommission | etc.
    city_code        VARCHAR(20)  NOT NULL,
    city_name        VARCHAR(100) NOT NULL,
    status           VARCHAR(20)  NOT NULL DEFAULT 'Pending',  -- Pending|Running|Completed|Failed
    progress_pct     TINYINT      NOT NULL DEFAULT 0,
    started_at       DATETIME     NULL,
    completed_at     DATETIME     NULL,
    error_message    TEXT         NULL,
    retry_count      TINYINT      NOT NULL DEFAULT 0,
    created_at       DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at       DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    INDEX idx_run (job_run_id),
    INDEX idx_period (year, month)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;
```

### New Files Created (New Automation Kay Liye):

| File | Kya Hai |
|------|---------|
| `Models/AutomationModels.cs` | 3 model classes |
| `Services/ICommissionAutomationService.cs` | Interface |
| `Services/CommissionAutomationService.cs` | Core automation logic |
| `Hubs/CommissionProgressHub.cs` | SignalR hub |
| `Controllers/AutomationController.cs` | Web endpoints |
| `Views/Automation/Commission.cshtml` | Live dashboard UI |
| `Data/DbInitializer.cs` (modified) | Table auto-creation |
| `Program.cs` (modified) | Service registration |
| `Views/Shared/_Navbar.cshtml` (modified) | Automation menu tab |

### SignalR Real-Time Updates:

```
Browser ──── WebSocket ──── SignalR Hub ─── CommissionProgressHub
                                │
                                │  BroadcastAsync() called on:
                                │  • Commission Running shuru
                                │  • Commission Completed
                                │  • Commission Failed
                                │
                                ▼
                         AutomationProgressUpdate {
                             LogId, Status, ProgressPct,
                             ErrorMessage, CityName,
                             CommissionType, RetryCount
                         }
```

### Resumability Logic:

```
StartAutomationAsync() called:
    │
    ├── existingEntries for (year, month)?
    │       │
    │       ├── YES → incompleteEntries = entries where Status != 'Completed'
    │       │           │
    │       │           ├── incompleteEntries.Any()?
    │       │           │     YES → RESUME: same jobRunId
    │       │           │             Reset retryCount < 3 entries to Pending
    │       │           │             Enqueue job
    │       │           │
    │       │           └── NO → All done → FRESH RE-RUN
    │       │                     New jobRunId, insert 950 rows, enqueue
    │       │
    │       └── NO → Brand new run
    │                 New jobRunId, insert 950 rows, enqueue
```

---

## 12. New Automation Kay Hardcoded Values

### A. System User ID
```csharp
private const string SystemUserId = "AUTOMATION";
// Purana system: logged-in user ID
// Naya automation: hamesha "AUTOMATION" string
```

### B. BillingStatus — Hardcoded True
```csharp
// CashCommission:
BillingStatus = true   // OLD: user manually checkbox tick karta tha

// OverLandCommission:
BillingStatus = true
AttendanceStatus = true   // OLD: do alag checkboxes tha

// ReturnCodCommission:
BillingStatus = true
```

### C. CommissionProcess Confirmations — Hardcoded True
```csharp
BillingStatusConfirmed = true
AttendanceStatusConfirmed = true
AllCommissionTypesConfirmed = true
// OLD: user ko tin alag checkboxes tick karne padte the
```

### D. Max Retry Count
```csharp
private const int MaxRetries = 3;
// 3 attempts per commission per city
```

### E. Exponential Backoff
```csharp
await Task.Delay(TimeSpan.FromSeconds(5 * attempt));
// Attempt 1 fail: 5 seconds wait
// Attempt 2 fail: 10 seconds wait
// Attempt 3 fail: permanent failure
```

### F. Commission Types Array (Fixed Order)
```csharp
private static readonly string[] CommissionTypes =
{
    "CashCommission",
    "CodCommission",
    "OverLandCommission",
    "ReturnCodCommission",
    "CommissionProcess"
};
```

### G. JobRunId Format
```csharp
private static string GenerateJobRunId() => Guid.NewGuid().ToString("N")[..20];
// GUID ke pehle 20 characters
// e.g., "a1b2c3d4e5f6a7b8c9d0"
```

### H. Hangfire Cron Schedule
```
"0 1 26 * *"
// Minute=0, Hour=1, Day=26, Month=*, DayOfWeek=*
// Matlab: Har mahine ki 26 tarikh ko raat 1 baje
```

### I. Error Message Truncation
```csharp
var errorMsg = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
// Error message 500 characters se zyada nahi hogi (DB column limit)
```

---

## 13. Old vs New — Side-by-Side Comparison

| Cheez | OLD Manual System | NEW Automation |
|-------|------------------|----------------|
| **Trigger** | Payroll staff manually page kholti thi | Hangfire: automatic `0 1 26 * *` ya ek button click |
| **City Selection** | Har commission par manually zone → city select | Khud `SELECT * FROM hr_city` karta hai — sab 190 cities |
| **User Input** | Year, Month, Zone, City, checkboxes | Sirf Year + Month (ya automatic) |
| **Confirmation Checkboxes** | Manually tick karo (Billing, Attendance, AllCommission) | Hardcoded `true` — na user se poocha jata hai |
| **Execution Speed** | 2–5 min per city × 950 operations = 30–80 ghante | Background mein parallel per commission within city |
| **Failure Handling** | Error aaya → user manually dobara chalaaye | Auto-retry 3x with exponential backoff, phir mark Failed |
| **Resume** | Koi mechanism nahi — server restart par sab dobara | Resume: completed skip, pending/failed retry |
| **Progress Visibility** | Sirf success/error message | Live SignalR dashboard: Running/Completed/Failed per cell |
| **User ID** | Logged-in payroll officer ka ID | `"AUTOMATION"` (constant string) |
| **Order Enforcement** | Manual discipline (human error possible) | Code mein fixed array — change nahi ho sakta |
| **Scheduling** | Manually 26 tarikh ko koi chalaata tha | Hangfire recurring job — automatic |
| **Commission Logic** | PayrollService methods (same) | **Same PayrollService methods** — logic identical |
| **Database Queries** | Same queries | **Same queries** — koi naya query nahi likha gaya |
| **Hardcoded Values** | Same hardcoded values in PayrollService | Same values + kuch automation-specific additions |
| **Idempotency** | Agar dobara chalao: "Commission Already Processed" error | Resume mode: completed skip; re-run mode: fresh run |

### Ahem Baat — Logic Mein Kya Sama Raha / Kya Badla:

> **SAMA RAHA (Unchanged)**: Saari commission calculation logic, SQL queries, JOIN structures, date window calculation, rate lookups, validation guards, transaction management, all hardcoded business values — **100% same old PayrollService methods hain**

> **NAYA KIYA GAYA**: Sirf orchestration layer — kaise aur kab yeh methods call hote hain. Automation layer ne naye methods nahi likhe, sirf existing methods ko automatically ek pipeline mein wrap kiya.

---

## 14. Packages Aur Technologies Used

### New NuGet Packages (New Automation Kay Liye Add Kiye):

| Package | Version | Kya Karta Hai |
|---------|---------|---------------|
| `Hangfire.AspNetCore` | 1.8.18 | ASP.NET Core integration, background job queueing, recurring jobs |
| `Hangfire.MySqlStorage` | 2.0.3 | MySQL mein Hangfire tables store karta hai (15+ Hangfire_ prefixed tables) |

### Already Existing (New packages nahi chaahiye the):

| Technology | Kahan Use Hoti Hai |
|------------|-------------------|
| **ASP.NET Core SignalR** | .NET 8 mein built-in — real-time dashboard updates |
| **Dapper** | Already tha — automation service mein bhi Dapper use kiya |
| **MySql.Data** | Already tha — HR database connection |
| **MySqlConnector** | Hangfire internally use karta hai (different driver) |

### Hangfire Configuration Issue (Resolved):

**Problem**: `MySqlConnector` (Hangfire ke andar) aur `MySql.Data` (hamara driver) alag SSL mode values support karte hain:
- `MySql.Data` → `SslMode=Disabled` ✅
- `MySqlConnector` → `SslMode=None` ✅ / `SslMode=Disabled` ❌

**Solution** (`Program.cs` mein):
```csharp
var hangfireConnStr = connectionString
    .Replace("SslMode=Disabled", "SslMode=None")
    .Replace("ConnectionReset=True;", "")
    .Replace("ConnectionReset=True", "");
// HR connection string ko Hangfire-compatible banaya
```

### Hangfire Architecture:

```
Hangfire.AspNetCore
    │
    ├── AddHangfire()       → Hangfire register, MySqlStorage configure
    ├── AddHangfireServer() → Background worker process
    ├── UseHangfireDashboard("/hangfire") → Admin UI at /hangfire
    └── RecurringJob.AddOrUpdate() → Monthly cron schedule register
```

### SignalR Architecture:

```
SignalR Hub (CommissionProgressHub)
    │
    ├── JoinRun(jobRunId)  → Browser joins group by jobRunId
    ├── LeaveRun(jobRunId) → Browser leaves group
    └── IHubContext<CommissionProgressHub>
            │
            └── Clients.Group(jobRunId).SendAsync("progressUpdate", data)
                     → Sirf us jobRun ke subscribers ko message
```

---

## 15. All Tables — Server-wise Complete List

### Server 1: `172.16.0.10` — HR Server

#### Database: `lcs_hr` (Main HR Database)

| Table | Rows (approx) | Commission Mein Role |
|-------|--------------|---------------------|
| `hr_city` | 190 | City master — automation isi se cities loop karta hai |
| `hr_regionalzones` | 11 | Zone names — dashboard mein show karne ke liye |
| `hr_locationmapping` | 199 | City ↔ Station ↔ Location mapping — sabhi commissions mein use |
| `hr_commissionpolicy` | — | Commission rates (new format) — ReturnCOD + OLE use karta hai |
| `hr_comm_insentives` | — | Legacy commission incentives — Commission Process use karta hai |
| `hr_employeeroutecode` | — | Courier ↔ Employee mapping — OLE, ReturnCOD, CommissionProcess |
| `hr_routecodes_hdr` | — | Route code header (porter flag) — Commission Process |
| `hr_employeepersonaldetail` | — | Employee info — ReturnCOD, OLE process pass |
| `hr_employeelocationdetails` | — | Employee current location — ReturnCOD, OLE |
| `hr_closeprocesses` | — | Month close lock — guard checks |
| `lcs_user_location` | — | User-city permission — OLD system: validate; NEW: AUTOMATION bypasses |
| `hr_cash_consignments` | ~18.9M | **Step 1 OUTPUT**: cash deliveries |
| `hr_vas_incentive_detail` | ~1.9M | **Step 1 OUTPUT**: VAS commissions |
| `hr_cod_consignments` | — | **Step 2 OUTPUT**: COD consignment records |
| `hr_all_cod_consignment` | ~39M | **Step 2 OUTPUT**: all COD activity log |
| `cod_returnshipments` | ~74K | **Step 2 OUTPUT**: return shipment tracking |
| `hr_codcommission` | ~184K | **Step 2 OUTPUT**: grouped COD commission |
| `hr_olecommission` | ~556K | **Step 3 OUTPUT**: OLE raw rows |
| `hr_rbi_incentive_detail` | large | **Step 3 OUTPUT**: RBI incentive rows |
| `hr_olecommissionprocess` | — | **Step 3 OUTPUT**: OLE process result |
| `hr_codreturn_consignments` | ~3.1M | **Step 4 OUTPUT**: return COD CNs |
| `hr_codreturncommission` | ~9K | **Step 4 OUTPUT**: grouped return COD |
| `hr_codreturncommissionprocess` | ~7.4K | **Step 4 OUTPUT**: return COD process |
| `hr_commissionprocess` | ~1.49M | **Step 5 OUTPUT**: master aggregation |
| `hr_acknowledgment` | ~237K | Audit log (ScreenID 1, 2, 3) |
| `hr_commission_automation_log` | 0 (new) | **NEW TABLE**: automation progress tracking |
| `hr_commissionpolicy` | — | Rate lookup |
| `hr_comm_insentives` | — | Legacy rates |
| `hr_employeeroutecode` | — | Route → Emp mapping |
| `hr_routecodes_hdr` | — | Route header |
| `couriercodetype` | — | Courier type names |

#### Database: `lcs_setup` (Cross-DB on same server)

| Table | Role |
|-------|------|
| `lcs_setup.locations` | Location master — sabhi commissions mein JOIN |

#### Database: `lcs` (Cross-DB on same server)

| Table | Role |
|-------|------|
| `lcs.city` | Overland zone info — Commission Process use karta hai |
| `lcs.zone_color` | Color zone — Commission Process |

---

### Server 2: `172.16.0.7` — MIS Server

#### Database: `lcs_db`

| Table | Commission | Role |
|-------|-----------|------|
| MIS-specific tables | **OverLand Commission** | OLE raw source data + RBI source data |

---

### Server 3: `172.16.0.6` — LHR Billing Server

#### Database: `lcs_billing`

| Table | Commission | Role |
|-------|-----------|------|
| Billing tables | **Cash Commission** | Cash consignment source data |

---

### Server 4: `172.16.0.18` — Central OPS Server

#### Database: `lcs_db` (connection name: `Central_OPS`)

| Table | Commission | Role |
|-------|-----------|------|
| `lcs_db.arival` | COD + Return COD | Main delivery/arrival data |
| `lcs_db.city` | Return COD | Hub name lookup |
| `lcs_db.cod_ranges` | COD + Return COD | Verify CN is COD range |
| `lcs_db.cod_download` | COD + Return COD | Booking/client details |

#### Database: `cod_payment_receive` (connection name: `Central_OPSNew`)

| Table | Commission | Role |
|-------|-----------|------|
| Payment tables | **COD Commission** | Deposit/payment dates for DateDif calc |

---

## Akhri Baat — Lead Kay Liye Summary

1. **Commission calculation logic** bilkul same hai old aur new mein — koi bhi business rule nahi badla gaya
2. **Naya sirf automation layer hai** — jo existing `PayrollService` methods ko orchestrate karta hai
3. **190 cities × 5 commissions = 950 operations** jo pehle 30-80 ghante manual kaam tha, ab automatic hota hai
4. **Step order business-critical hai** — Step 5 (Master) HAMESHA steps 1–4 ke baad chalega kyunki woh unki tables padta hai
5. **3 external servers** use hote hain — MIS (7), Billing (6), Central_OPS (18) — HR server (10) primary hai
6. **Hangfire + SignalR** naye packages hain — baaki sab existing infrastructure use kiya
7. **Resumability** guarantee karta hai ke agar system crash bhi kare, dobara start par sirf incomplete kaam run hoga
