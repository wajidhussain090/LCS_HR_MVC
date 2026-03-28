# Commission — Hardcoded Values vs Database Values
### Old Manual System aur New Automation System ka Comparison
> **Project**: LCS_HR_MVC | **Tayyar Kiya Gaya**: March 2026

---

## Sabse Pehle — Ahem Baat

New Automation System ne **koi naya commission calculation code nahi likha**.
Automation ne sirf existing `PayrollService` methods ko automatically call kiya hai.

```
OLD SYSTEM (Manual):
User → Screen → PayrollService.ProcessXxxCommissionAsync()

NEW AUTOMATION:
Hangfire → CommissionAutomationService → PayrollService.ProcessXxxCommissionAsync()
                                          ↑
                                    SAME METHOD
                                    SAME FILE
                                    SAME QUERIES
                                    SAME HARDCODED VALUES
                                    SAME DB TABLES
```

**Isliye**: Old mein jo bhi hardcoded tha — new automation mein bhi wohi hardcoded hai.
Old mein jo bhi DB se aata tha — new automation mein bhi wohi DB se aata hai.

---

## CODE MEIN HARDCODED VALUES
### (Yeh change karne ke liye developer chahiye — DB ya screen se nahi badlate)

---

### 1. Commission Period Date Window
**File**: `Services/PayrollService.Commission.cs`

```csharp
private const int CommissionStartDay  = 21;   // Period 21 tarikh se shuru (pichla mahina)
private const int CommissionEndDay    = 20;   // Period 20 tarikh par khatam (isi mahina)
private const int CommissionStartDiff = -1;   // -1 month = pichle mahine ka 21
```

| Old System | New Automation |
|-----------|----------------|
| Same constants use hote the | Same constants use hote hain — unchanged |

---

### 2. Return COD — Parcel Tier Thresholds
**File**: `Services/PayrollService.ReturnCodCommission.cs`

```sql
CASE
    WHEN CodeTypeId IN (3, 4)  THEN RateID = 103   -- Special courier type
    WHEN CN_Count <= 3000      THEN RateID = 100   -- Tier 1
    WHEN CN_Count <= 10000     THEN RateID = 101   -- Tier 2
    ELSE                            RateID = 102   -- Tier 3
END
```

| Tier | Parcels | RateID | Rate Amount |
|------|---------|--------|-------------|
| Tier 1 | 1 – 3,000 | 100 | `hr_commissionpolicy` se aata hai |
| Tier 2 | 3,001 – 10,000 | 101 | `hr_commissionpolicy` se aata hai |
| Tier 3 | 10,001+ | 102 | `hr_commissionpolicy` se aata hai |
| Special | CodeType 3 ya 4 | 103 | `hr_commissionpolicy` se aata hai |

> **3000 aur 10000 yeh thresholds hardcoded hain** — sirf actual rate DB mein hai
> Old System = New Automation = Same thresholds

---

### 3. Weight Category Thresholds
**File**: `Services/PayrollService.Commission.cs` — `AppendCommissionSourceQueriesCore()`

```sql
IF(Weight < 501,   '500GM', ...)    -- 500 grams
IF(Weight < 1001,  '1KG',   ...)   -- 1 KG
IF(Weight < 2001,  'KG',    ...)   -- 2 KG
IF(Weight < 5001,  'KG',    ...)   -- 5 KG
IF(Weight < 10001, 'KG',    ...)   -- 10 KG
IF(Weight < 15001, 'KG',    ...)   -- 15 KG
IF(Weight < 25001, 'KG',    ...)   -- 25 KG
```

> Yeh weight boundaries hardcoded hain — na DB mein, na screen par
> Old System = New Automation = Same weight thresholds

---

### 4. Shipment Type IDs (Shipment_id)
**File**: `Services/PayrollService.Commission.cs` — queries mein hardcoded

| Shipment_id | Commission Type |
|------------|-----------------|
| 17, 9, 40, 41 | Overnight |
| 21, 65, 68, 71 | YellowBox 1KG |
| 22, 66, 69, 72 | YellowBox 2KG |
| 23, 52, 67, 70, 73 | YellowBox 5KG |
| 24 | YellowBox 10KG |
| 32 | YellowBox 15KG |
| 25, 53 | YellowBox 25KG |
| 3, 8 | OverLand |
| 26 | LoveLine |
| 27 | MOFA Office to Office |
| 28 | MOFA Office to Doorstep |
| 48 | All In One |
| 49 | Document Care |
| 6, 7, 34, 47 | International |
| 10, 20, 61 | Flayer (vendor_id = 0) |
| 4 | MTD |
| 99 | Economy |

> Old System = New Automation = Same Shipment IDs

---

### 5. OverLand Commission — RateID Array
**File**: `Services/PayrollService.OverLandCommission.cs`

```csharp
private static readonly int[] OverLandProcessRateIds =
{ 1, 2, 3, 4, 5, 8, 11, 12, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95 };
```

| RateIDs | Sub-Type |
|---------|----------|
| 2, 3, 4 | OPS Staff |
| 1, 5 | OLE Leopards |
| 8 | Express Booking INTL |
| 11, 12 | Delivery Credit |
| 84–95 | RBI Credits (12 tiers) |

> Old System = New Automation = Same RateID array

---

### 6. COD — Excluded Client IDs
**File**: `Services/PayrollService.CodCommission.cs` — SQL query mein

```sql
AND cod.client_id NOT IN (
    49676, 545237, 545238, 567515, 21298, 21314,
    554908, 90883, 229699
)
```

> Yeh clients hamesha COD commission se exclude hain
> Old System = New Automation = Same excluded clients

---

### 7. Return COD — Delivery Status Filter
**File**: `Services/PayrollService.ReturnCodCommission.cs`

```sql
AND a.STATUS IN ('DS', 'DR', 'DW')
-- DS = Delivered Standard
-- DR = Delivered Return
-- DW = Delivered to Warehouse
```

> Old System = New Automation = Same status filter

---

### 8. Location Type Exclusions (OverLand)
**File**: `Services/PayrollService.OverLandCommission.cs`

```sql
AND l.LocationTypeID NOT IN (1, 8, 7, 2, 9, 3, 11, 10)
```

> Old System = New Automation = Same exclusions

---

### 9. Courier Code Type Exclusions
**File**: Multiple PayrollService files

```sql
CodeType NOT IN (3, 10, 11)   -- Commission Process
CodeType NOT IN (10, 11)      -- Return COD + OverLand process pass
```

> Old System = New Automation = Same exclusions

---

### 10. Acknowledgment ScreenIDs
**File**: `Services/PayrollService.ReturnCodCommission.cs`, `PayrollService.Commission.cs`

```sql
ScreenID = 1  →  Cash Commission audit log
ScreenID = 2  →  Return COD Commission audit log
ScreenID = 3  →  Commission Process (Master) audit log
```

> Old System = New Automation = Same ScreenIDs

---

### 11. Return COD — ROW_NUMBER() Latest Entry Logic
**File**: `Services/PayrollService.ReturnCodCommission.cs`

```sql
ROW_NUMBER() OVER (PARTITION BY a.CN_NUMBER ORDER BY a.COUR_DATE DESC) AS rn
-- Phir: WHERE rn = 1
```
Ek CN kay multiple entries ho sakti hain — sirf latest entry commission mein count hoti hai.

> Old System = New Automation = Same logic

---

### 12. Batch Insert Size (Cash Commission)
**File**: `Services/PayrollService.CashCommission.cs`

```csharp
foreach (CashCommissionSourceRow[] batch in sourceRows.Chunk(1000))
// 1000 rows per batch
```

> Old System = New Automation = Same batch size

---

## DATABASE SE AANE WALI VALUES
### (Yeh Setup Screens ya DB se change ho sakti hain — code touch nahi karna)

---

### 1. Per-City Basic Commission Rates
**Table**: `lcs_hr.hr_comm_rates`
**Screen**: `/Setup/Payroll/CommissionRates`

| Column | Commission Type |
|--------|----------------|
| `DOM_Cash` | Domestic Cash per parcel rate |
| `DOM_Credit` | Domestic Credit per parcel rate |
| `LCL_Cash` | Local Cash rate |
| `LCL_Credit` | Local Credit rate |
| `LCL_DLD` | Local Delivered rate |
| `COD` | COD commission rate |
| `INTL` | International rate |
| `Porter` | Porter commission |
| `PMCL` | PMCL rate |

> Old System → DB read karta tha → New Automation → Same DB read karta hai

---

### 2. Return COD + OverLand Actual Rates (Rupees per parcel)
**Table**: `lcs_hr.hr_commissionpolicy`

```sql
SELECT RateID, Type, Rate, RateType, IsPercent
FROM hr_commissionpolicy
WHERE IsDeleted = 0
```

| RateID | Kahan Use Hota Hai |
|--------|-------------------|
| 100 | Return COD Tier 1 (≤3000) actual rate |
| 101 | Return COD Tier 2 (≤10000) actual rate |
| 102 | Return COD Tier 3 (>10000) actual rate |
| 103 | Return COD Special type rate |
| 104 | OPS Incentive rate |
| 1–12, 84–95 | OverLand/RBI sub-type rates |

> Old System = New Automation = Same table, same query

---

### 3. Legacy Incentive Rates
**Table**: `lcs_hr.hr_comm_insentives`

```sql
SELECT * FROM hr_comm_insentives hci
```

Commission Process (Master) is table ko `dtRates` DataTable mein load karta hai aur calculations mein use karta hai.

> Old System = New Automation = Same table, same query

---

### 4. City List (Automation Loop)
**Table**: `lcs_hr.hr_city`

```sql
SELECT Code, FullName FROM hr_city ORDER BY FullName ASC
```

Old System mein user manually city select karta tha.
New Automation mein **yeh table se sab cities khud loop hoti hain**.

> Yeh NEW automation ka addition hai — old mein hardcoded nahi tha

---

### 5. Employee Route Codes
**Table**: `lcs_hr.hr_employeeroutecode`

```sql
WHERE IFNULL(CodeType, 0) NOT IN (3, 10, 11)
  AND citycode = @CityCode
  AND @SalaryDate BETWEEN fromdate AND IFNULL(todate, '2099-08-28')
```

Courier ki city assignment, route code, employee number — sab DB se aata hai.

> Old System = New Automation = Same table, same query

---

### 6. Commission Eligibility
**Table**: `lcs_hr.hr_commissioneligibility` (via `hr_commissionpolicy`)
**Screen**: `/Setup/Payroll/CommissionEligibility`

Kaun sa employee kaun si commission ka eligible hai — DB se aata hai.

> Old System = New Automation = Same

---

### 7. Station ID aur Location ID Mapping
**Table**: `lcs_hr.hr_locationmapping` + `lcs_setup.locations`

```sql
SELECT DISTINCT lm.BStationId
FROM hr_locationmapping lm
WHERE lm.GlLocationId IN (
    SELECT l.LocationID FROM lcs_setup.locations l
    WHERE l.BILLINGCITYID = (
        SELECT c.station_id FROM hr_city c WHERE c.Code = @CityCode
    )
)
```

City code se station IDs nikalna — sabhi commissions mein use hota hai.

> Old System = New Automation = Same query

---

## SIRF NEW AUTOMATION KI APNI VALUES
### (Yeh old system mein nahi thi — automation kay liye add ki gayi hain)

| Value | Old System | New Automation |
|-------|-----------|----------------|
| `SystemUserId` | Logged-in user ka ID | `"AUTOMATION"` (constant) |
| `BillingStatus` | User manually checkbox tick karta tha | `true` (hardcoded) |
| `AttendanceStatus` | User manually checkbox tick karta tha | `true` (hardcoded) |
| `AllCommissionTypesConfirmed` | User manually tick karta tha | `true` (hardcoded) |
| Max Retry Count | Koi retry nahi tha | `3` (hardcoded) |
| Retry Backoff | Koi backoff nahi tha | `5s × attempt` (hardcoded) |
| Hangfire Cron | Koi auto-schedule nahi tha | `"0 1 26 * *"` (hardcoded) |
| JobRunId Format | Koi concept nahi tha | `Guid[..20]` |
| Error truncation | N/A | `500 characters` (hardcoded) |

---

## FINAL SUMMARY

```
┌──────────────────────────────────────────────────────────────────┐
│  Commission Calculation Logic (PayrollService)                   │
│                                                                  │
│  OLD SYSTEM ────────────────► PayrollService.ProcessXxx()        │
│  NEW AUTOMATION ────────────► PayrollService.ProcessXxx()        │
│                                      │                          │
│                               SAME METHOD                        │
│                               SAME HARDCODED VALUES             │
│                               SAME DB QUERIES                    │
│                               SAME DB TABLES                     │
└──────────────────────────────────────────────────────────────────┘

  Automation ne sirf WRAPPER likha hai — commission logic ZERO% nahi badli
```
