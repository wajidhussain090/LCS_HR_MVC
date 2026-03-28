using System.Data;
using System.Globalization;
using Dapper;
using LCS_HR_MVC.Data;
using LCS_HR_MVC.Models;
using LCS_HR_MVC.Models.Payroll;
using LCS_HR_MVC.Models.Report;
using LCS_HR_MVC.Models.Settlement;
using LCS_HR_MVC.Services;
using Microsoft.Extensions.Configuration;
using MySql.Data.MySqlClient;

var mvcProjectDir = ResolveMvcProjectDirectory();
var configuration = new ConfigurationBuilder()
    .SetBasePath(mvcProjectDir)
    .AddJsonFile("appsettings.json", optional: false)
    .AddEnvironmentVariables()
    .Build();

var connectionFactory = new MySqlConnectionFactory(configuration);
var employeeService = new EmployeeService(connectionFactory);
var payrollService = new PayrollService(connectionFactory, configuration);
var reportService = new ReportService(connectionFactory);
var settlementService = new SettlementService(connectionFactory);
const string auditUserId = "001";
var validationScope = Environment.GetEnvironmentVariable("VALIDATION_SCOPE");
var codYearOverride = Environment.GetEnvironmentVariable("COD_YEAR");
var codMonthOverride = Environment.GetEnvironmentVariable("COD_MONTH");
var codCityOverride = Environment.GetEnvironmentVariable("COD_CITY_CODE");
var codValidationMode = Environment.GetEnvironmentVariable("COD_VALIDATION_MODE");
var returnCodYearOverride = Environment.GetEnvironmentVariable("RETURN_COD_YEAR");
var returnCodMonthOverride = Environment.GetEnvironmentVariable("RETURN_COD_MONTH");
var returnCodCityOverride = Environment.GetEnvironmentVariable("RETURN_COD_CITY_CODE");
var returnCodValidationMode = Environment.GetEnvironmentVariable("RETURN_COD_VALIDATION_MODE");
var cashYearOverride = Environment.GetEnvironmentVariable("CASH_YEAR");
var cashMonthOverride = Environment.GetEnvironmentVariable("CASH_MONTH");
var cashCityOverride = Environment.GetEnvironmentVariable("CASH_CITY_CODE");
var cashCnLimitOverride = Environment.GetEnvironmentVariable("CASH_CN_LIMIT");
var overLandYearOverride = Environment.GetEnvironmentVariable("OVERLAND_YEAR");
var overLandMonthOverride = Environment.GetEnvironmentVariable("OVERLAND_MONTH");
var overLandCityOverride = Environment.GetEnvironmentVariable("OVERLAND_CITY_CODE");

using var connection = connectionFactory.CreateConnection() as MySqlConnection
    ?? throw new InvalidOperationException("MySQL connection could not be created.");

await connection.OpenAsync();

if (string.Equals(validationScope, "cod", StringComparison.OrdinalIgnoreCase))
{
    if (ShouldRunValidationStep(codValidationMode, "backfill"))
    {
        await RunCodCommissionBackfillValidationAsync(connection, configuration, payrollService, auditUserId, codYearOverride, codMonthOverride, codCityOverride);
    }

    if (ShouldRunValidationStep(codValidationMode, "preview"))
    {
        await RunCodCommissionPreviewAsync(connection, payrollService, auditUserId, codYearOverride, codMonthOverride, codCityOverride);
    }

    if (ShouldRunValidationStep(codValidationMode, "audit"))
    {
        await RunCodCommissionHistoricalAuditAsync(connection, auditUserId, codYearOverride, codMonthOverride, codCityOverride);
    }
}
else if (string.Equals(validationScope, "returncod", StringComparison.OrdinalIgnoreCase))
{
    if (ShouldRunValidationStep(returnCodValidationMode, "preview"))
    {
        await RunReturnCodCommissionPreviewAsync(connection, payrollService, auditUserId, returnCodYearOverride, returnCodMonthOverride, returnCodCityOverride);
    }

    if (ShouldRunValidationStep(returnCodValidationMode, "audit"))
    {
        await RunReturnCodCommissionHistoricalAuditAsync(connection, auditUserId, returnCodYearOverride, returnCodMonthOverride, returnCodCityOverride);
    }
}
else if (string.Equals(validationScope, "cash", StringComparison.OrdinalIgnoreCase))
{
    await RunCashCommissionPreviewAsync(connection, payrollService, auditUserId, cashYearOverride, cashMonthOverride, cashCityOverride);
}
else if (string.Equals(validationScope, "cash-audit", StringComparison.OrdinalIgnoreCase))
{
    await RunCashCommissionAuditAsync(connection, payrollService, auditUserId, cashYearOverride, cashMonthOverride, cashCityOverride);
}
else if (string.Equals(validationScope, "cash-vas-source-audit", StringComparison.OrdinalIgnoreCase))
{
    await RunCashVasSourceAuditAsync(connection, payrollService, auditUserId, cashYearOverride, cashMonthOverride, cashCityOverride, cashCnLimitOverride);
}
else if (string.Equals(validationScope, "overland", StringComparison.OrdinalIgnoreCase))
{
    await RunOverLandCommissionPreviewAsync(connection, payrollService, auditUserId, overLandYearOverride, overLandMonthOverride, overLandCityOverride);
}
else if (string.Equals(validationScope, "overland-audit", StringComparison.OrdinalIgnoreCase))
{
    await RunOverLandCommissionAuditAsync(connection, payrollService, auditUserId, overLandYearOverride, overLandMonthOverride, overLandCityOverride);
}
else if (string.Equals(validationScope, "overland-source-audit", StringComparison.OrdinalIgnoreCase))
{
    await RunOverLandSourceAuditAsync(connection, payrollService, auditUserId, overLandYearOverride, overLandMonthOverride, overLandCityOverride);
}
else if (string.Equals(validationScope, "commission-candidates", StringComparison.OrdinalIgnoreCase))
{
    await RunCommissionCandidateDiscoveryAsync(connection, configuration, auditUserId);
}
else
{
    await RunIncrementParityPreviewAsync(connection, employeeService, auditUserId);
    await RunReportSmokeTestAsync(connection, reportService);
    await RunAttendanceSmokeTestAsync(connection, auditUserId, connectionFactory.ConnectionString);
    await RunCodCommissionPreviewAsync(connection, payrollService, auditUserId, codYearOverride, codMonthOverride, codCityOverride);
    await RunCodCommissionHistoricalAuditAsync(connection, auditUserId, codYearOverride, codMonthOverride, codCityOverride);
    await RunReturnCodCommissionPreviewAsync(connection, payrollService, auditUserId, returnCodYearOverride, returnCodMonthOverride, returnCodCityOverride);
    await RunReturnCodCommissionHistoricalAuditAsync(connection, auditUserId, returnCodYearOverride, returnCodMonthOverride, returnCodCityOverride);
    await RunCommissionProcessPreviewAsync(connection, payrollService, auditUserId);
    await RunSalaryProcessPreviewAsync(connection, payrollService, auditUserId);
    await RunFinalSettlementPreviewAsync(connection, settlementService, auditUserId);
    await RunFinalSettlementReplayAuditAsync(connection, settlementService, auditUserId);
    await RunFinalSettlementHistoryAuditAsync(connection);
}

static bool ShouldRunValidationStep(string? mode, string step)
{
    if (string.IsNullOrWhiteSpace(mode) || string.Equals(mode, "all", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }

    string[] requestedModes = mode
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    return requestedModes.Any(item => string.Equals(item, step, StringComparison.OrdinalIgnoreCase));
}

static bool IsLockWaitTimeout(MySqlException exception) =>
    exception.Number == 1205
    || exception.Message.Contains("Lock wait timeout", StringComparison.OrdinalIgnoreCase);

static async Task RunIncrementParityPreviewAsync(
    MySqlConnection connection,
    EmployeeService employeeService,
    string auditUserId)
{
    var candidates = (await connection.QueryAsync<PendingIncrementCandidate>(
        @"SELECT
              inc.Code,
              TRIM(inc.ID) AS EmpNo,
              inc.Type,
              inc.FromDate,
              inc.Amount
          FROM hr_increment inc
          INNER JOIN hr_employeesalarydetails sal ON sal.Emp_No = TRIM(inc.ID)
          WHERE inc.IncStatusId = 1
          ORDER BY inc.Amount ASC, inc.Code DESC
          LIMIT 8")).ToList();

    if (candidates.Count == 0)
    {
        Console.WriteLine("No pending increments were found to preview.");
        Console.WriteLine();
        return;
    }

    var baseline = new Dictionary<string, IncrementBaseline>();
    var formulaSnapshots = new Dictionary<string, IncrementFormulaSnapshot>();

    foreach (var candidate in candidates)
    {
        baseline[candidate.Code] = await connection.QuerySingleAsync<IncrementBaseline>(
            @"SELECT
                  inc.IncStatusId AS IncrementStatusId,
                  sal.SalaryAmount,
                  (
                      SELECT COUNT(*)
                      FROM hr_employeead_details ad
                      WHERE ad.Emp_No = sal.Emp_No
                        AND ad.EffectiveTo IS NULL
                        AND ad.IsFixedAllownce = b'1'
                  ) AS OpenFixedAllowanceCount
              FROM hr_increment inc
              INNER JOIN hr_employeesalarydetails sal ON sal.Emp_No = TRIM(inc.ID)
              WHERE inc.Code = @Code",
            new { candidate.Code });

        formulaSnapshots[candidate.Code] = await connection.QuerySingleAsync<IncrementFormulaSnapshot>(
            @"SELECT
                  COALESCE(SUM(CASE WHEN inc.Type = 'I' AND inc.FromDate <= NOW() THEN inc.Amount ELSE 0 END), 0) AS TotalIncrements,
                  COALESCE(SUM(CASE WHEN inc.Type = 'D' AND inc.FromDate <= NOW() THEN inc.Amount ELSE 0 END), 0) AS TotalDecrements
              FROM hr_increment inc
              WHERE TRIM(inc.ID) = @EmpNo",
            new { candidate.EmpNo });
    }

    var previewInput = candidates.Select(candidate => new IncrementApprovalModel
    {
        Code = candidate.Code,
        EmpNo = candidate.EmpNo,
        Type = candidate.Type,
        FromDate = candidate.FromDate,
        Amount = candidate.Amount,
        SelectedStatusId = 2
    }).ToList();

    var previewResults = await employeeService.PreviewIncrementApprovalsAsync(previewInput, auditUserId);

    var afterPreview = new Dictionary<string, IncrementBaseline>();
    foreach (var candidate in candidates)
    {
        afterPreview[candidate.Code] = await connection.QuerySingleAsync<IncrementBaseline>(
            @"SELECT
                  inc.IncStatusId AS IncrementStatusId,
                  sal.SalaryAmount,
                  (
                      SELECT COUNT(*)
                      FROM hr_employeead_details ad
                      WHERE ad.Emp_No = sal.Emp_No
                        AND ad.EffectiveTo IS NULL
                        AND ad.IsFixedAllownce = b'1'
                  ) AS OpenFixedAllowanceCount
              FROM hr_increment inc
              INNER JOIN hr_employeesalarydetails sal ON sal.Emp_No = TRIM(inc.ID)
              WHERE inc.Code = @Code",
            new { candidate.Code });
    }

    Console.WriteLine("Increment approval dry-run preview completed.");
    Console.WriteLine();

    int formulaMismatchCount = 0;
    foreach (var result in previewResults)
    {
        var before = baseline[result.Code];
        var after = afterPreview[result.Code];
        var formula = formulaSnapshots[result.Code];

        var rollbackOk =
            before.IncrementStatusId == after.IncrementStatusId &&
            before.SalaryAmount == after.SalaryAmount &&
            before.OpenFixedAllowanceCount == after.OpenFixedAllowanceCount;

        var legacyFormulaSalary = result.BasicSalary - (formula.TotalIncrements - formula.TotalDecrements);
        var formulaMatches = legacyFormulaSalary == result.SalaryAmountToPersist;
        if (!formulaMatches)
        {
            formulaMismatchCount++;
        }

        Console.WriteLine($"Code: {result.Code}");
        Console.WriteLine($"Employee: {result.EmpNo}");
        Console.WriteLine($"Type: {result.Type}");
        Console.WriteLine($"Amount: {result.IncrementAmount}");
        Console.WriteLine($"Fix Gross Before -> After: {result.FixGrossBefore} -> {result.FixGrossAfter}");
        Console.WriteLine($"Basic Salary: {result.BasicSalary}");
        Console.WriteLine($"Breakup: HR={result.HouseRent}, MD={result.Medical}, UT={result.Utility}");
        Console.WriteLine($"Legacy Formula Salary: {result.BasicSalary} - ({formula.TotalIncrements} - {formula.TotalDecrements}) = {legacyFormulaSalary}");
        Console.WriteLine($"Salary Amount To Persist: {result.SalaryAmountToPersist}");
        Console.WriteLine($"Legacy Formula Match: {(formulaMatches ? "Yes" : "No")}");
        Console.WriteLine($"Low Salary Case (<= 1000): {(result.SalaryAmountToPersist <= 1000 ? "Yes" : "No")}");
        Console.WriteLine($"Allowance Codes: {result.AllowanceCodes}");
        Console.WriteLine($"Fixed Allowance Rows Closed/Inserted: {result.ClosedFixedAllowanceRows}/{result.InsertedFixedAllowanceRows}");
        Console.WriteLine($"Allowance Master Rows Created: {result.CreatedAllowanceMasterRows}");
        Console.WriteLine($"Rollback Integrity Preserved: {(rollbackOk ? "Yes" : "No")}");
        Console.WriteLine();
    }

    Console.WriteLine($"Increment preview formula mismatches: {formulaMismatchCount}");
    Console.WriteLine();
}

static async Task RunReportSmokeTestAsync(MySqlConnection connection, ReportService reportService)
{
    var reportSample = await connection.QueryFirstOrDefaultAsync<ReportSample>(
        @"SELECT
              h.SalaryYear AS Year,
              h.SalaryMonth AS Month,
              h.Emp_No AS EmpNo,
              lul.userid AS UserId
          FROM hr_salaryprocessed_hdr h
          INNER JOIN hr_employeepersonaldetail p ON p.EMP_NO = h.Emp_No
          INNER JOIN lcs_user_location lul ON lul.city_code = p.P_CITY_CODE
          ORDER BY h.SalaryYear DESC, h.SalaryMonth DESC, h.Emp_No ASC
          LIMIT 1");

    if (reportSample == null)
    {
        Console.WriteLine("No processed salary record was found for report validation.");
        Console.WriteLine();
        return;
    }

    Console.WriteLine("Report smoke test completed.");
    Console.WriteLine();

    foreach (var reportType in new[] { "PaySlips", "SalariesDetails", "SalaryBreakup", "CommissionBreakup", "EmployeesList" })
    {
        var reportModel = new ReportViewModel
        {
            ReportType = reportType,
            Year = reportSample.Year,
            Month = reportSample.Month,
            EmpNo = reportSample.EmpNo
        };

        try
        {
            var data = await reportService.GetReportDataAsync(reportModel, reportSample.UserId);
            var firstRowColumns = data.Count > 0
                ? string.Join(", ", data[0].Keys.Take(5))
                : "No columns";

            Console.WriteLine($"{reportType}: Rows={data.Count}; Sample Columns={firstRowColumns}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{reportType}: FAILED - {ex.Message}");
        }
    }

    Console.WriteLine();
}

static async Task RunAttendanceSmokeTestAsync(MySqlConnection connection, string auditUserId, string legacyCalculatorConnectionString)
{
    var attendanceSample = await connection.QueryFirstOrDefaultAsync<AttendanceSample>(
        @"SELECT
              p.P_CITY_CODE AS CityCode,
              COUNT(DISTINCT a.emp_no) AS EmployeeCount,
              MAX(DATE(a.CHECKTIME)) AS LastCheckDate
          FROM hr_employeeattendance a
          INNER JOIN hr_employeepersonaldetail p ON p.EMP_NO = a.emp_no
          WHERE a.Status <> 'D'
            AND p.LEFT_DATE IS NULL
            AND DATE(a.CHECKTIME) >= DATE_SUB(CURDATE(), INTERVAL 120 DAY)
          GROUP BY p.P_CITY_CODE
          HAVING COUNT(DISTINCT a.emp_no) > 0
          ORDER BY COUNT(DISTINCT a.emp_no) ASC, MAX(DATE(a.CHECKTIME)) DESC
          LIMIT 1");

    if (attendanceSample == null)
    {
        Console.WriteLine("Attendance smoke test skipped because no recent raw attendance sample was found.");
        Console.WriteLine();
        return;
    }

    var (sampleYear, sampleMonth) = ResolvePayrollCycle(attendanceSample.LastCheckDate);

    DAL.ConnectionString = legacyCalculatorConnectionString;
    StateHelper.userid = auditUserId;

    Console.WriteLine("Attendance smoke test completed.");
    Console.WriteLine();

    try
    {
        using var calculator = new AttendanceCalculator(
            sampleYear,
            sampleMonth,
            LogsDataMode.CityWise,
            attendanceSample.CityCode,
            false,
            connection);

        var resultSet = calculator.ProcessAttendance();
        var adjustmentsValid = ValidateAttendanceAdjustments(resultSet, out var wrongAdjustments);

        Console.WriteLine($"City: {attendanceSample.CityCode}");
        Console.WriteLine($"Payroll Period: {sampleYear}-{sampleMonth:00}");
        Console.WriteLine($"Latest Raw Log Date: {attendanceSample.LastCheckDate:yyyy-MM-dd}");
        Console.WriteLine($"Employees with Raw Logs: {attendanceSample.EmployeeCount}");
        Console.WriteLine($"Processed Rows: {resultSet.Rows.Count}");
        Console.WriteLine($"Wrong Adjustments Detected: {wrongAdjustments.Rows.Count}");
        Console.WriteLine($"Adjustment Validation Passed: {(adjustmentsValid ? "Yes" : "No")}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"Attendance smoke test FAILED - {ex.Message}");
    }

    Console.WriteLine();
}

static async Task RunCodCommissionBackfillValidationAsync(
    MySqlConnection connection,
    IConfiguration configuration,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting COD commission deposit-date backfill validation...");
    Console.Out.Flush();

    var candidates = new List<CodCommissionBackfillCandidate>();
    int forcedYear = 0;
    int forcedMonth = 0;
    bool hasForcedCandidate = int.TryParse(yearOverride, out forcedYear)
        && int.TryParse(monthOverride, out forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride);

    if (hasForcedCandidate)
    {
        candidates.Add(new CodCommissionBackfillCandidate
        {
            Year = forcedYear,
            Month = forcedMonth,
            CityCode = cityOverride!.Trim()
        });
    }
    else
    {
        candidates = (await connection.QueryAsync<CodCommissionBackfillCandidate>(
            @"SELECT
                  hc.Year,
                  hc.Month,
                  hc.City AS CityCode,
                  CASE
                      WHEN EXISTS (
                          SELECT 1
                          FROM lcs_hr.hr_codcommission cc
                          WHERE cc.Year = hc.Year
                            AND cc.Month = hc.Month
                            AND cc.City = hc.City
                      ) THEN 1
                      ELSE 0
                  END AS IsProcessed
              FROM lcs_hr.hr_closeprocesses hc
              INNER JOIN lcs_user_location ul ON ul.city_code = hc.City AND ul.userid = @UserId
              WHERE STR_TO_DATE(CONCAT(hc.Year, '-', LPAD(hc.Month, 2, '0'), '-20'), '%Y-%m-%d') < CURDATE()
              GROUP BY hc.Year, hc.Month, hc.City
              ORDER BY IsProcessed DESC, hc.Year DESC, hc.Month DESC, hc.City ASC
              LIMIT 24;",
            new { UserId = auditUserId })).ToList();
    }

    if (candidates.Count == 0)
    {
        Console.WriteLine("COD backfill validation skipped because no authorized city/month candidates were found.");
        Console.WriteLine();
        return;
    }

    string? operationsConnectionString = configuration.GetConnectionString("Central_OPS");
    if (string.IsNullOrWhiteSpace(operationsConnectionString))
    {
        Console.WriteLine("COD backfill validation skipped because the Central_OPS connection string is not configured.");
        Console.WriteLine();
        return;
    }

    await using var operationsConnection = new MySqlConnection(operationsConnectionString);
    await operationsConnection.OpenAsync();

    CodCommissionBackfillCandidate? selectedCandidate = null;
    List<string> selectedStations = new();
    CodCommissionStateSnapshot selectedState = new();
    int selectedExpectedBackfill = 0;
    int selectedHistoricalBackfill = 0;
    string selectedExpectedBackfillBasis = "Source query";
    bool selectedExpectedBackfillFromSource = true;

    foreach (CodCommissionBackfillCandidate candidate in candidates)
    {
        List<string> stationIds = await GetCodCommissionStationIdsAsync(connection, candidate.CityCode);
        if (stationIds.Count == 0)
        {
            continue;
        }

        (DateTime fromDate, DateTime toDate) = ResolveCodCommissionWindow(candidate.Year, candidate.Month);
        CodCommissionStateSnapshot state = await LoadCodCommissionStateSnapshotAsync(
            connection,
            candidate.Year,
            candidate.Month,
            candidate.CityCode,
            stationIds);

        candidate.IsProcessed = state.CommissionRows > 0 ? 1 : candidate.IsProcessed;

        int historicalBackfill = candidate.IsProcessed == 1
            ? await GetHistoricalCodBackfillCountAsync(connection, candidate.Year, candidate.Month, stationIds)
            : 0;

        int expectedBackfill;
        string expectedBackfillBasis;
        bool expectedBackfillFromSource;

        if (hasForcedCandidate && historicalBackfill > 0)
        {
            expectedBackfill = historicalBackfill;
            expectedBackfillBasis = "Historical processed rows fallback";
            expectedBackfillFromSource = false;
        }
        else
        {
            if (hasForcedCandidate)
            {
                Console.WriteLine($"Backfill Candidate: {candidate.CityCode} | {candidate.Year}-{candidate.Month:00} | Counting source backfill candidates...");
                Console.Out.Flush();
            }

            expectedBackfill = await GetExpectedCodBackfillCountAsync(operationsConnection, stationIds, fromDate, toDate);
            expectedBackfillBasis = "Source query";
            expectedBackfillFromSource = true;
        }

        if (expectedBackfill <= 0)
        {
            continue;
        }

        bool shouldReplace = selectedCandidate == null
            || candidate.IsProcessed > selectedCandidate.IsProcessed
            || (candidate.IsProcessed == selectedCandidate.IsProcessed && expectedBackfill > selectedExpectedBackfill)
            || (candidate.IsProcessed == selectedCandidate.IsProcessed
                && expectedBackfill == selectedExpectedBackfill
                && (candidate.Year > selectedCandidate.Year
                    || (candidate.Year == selectedCandidate.Year && candidate.Month > selectedCandidate.Month)));

        if (!shouldReplace)
        {
            continue;
        }

        selectedCandidate = candidate;
        selectedStations = stationIds;
        selectedExpectedBackfill = expectedBackfill;
        selectedHistoricalBackfill = historicalBackfill;
        selectedExpectedBackfillBasis = expectedBackfillBasis;
        selectedExpectedBackfillFromSource = expectedBackfillFromSource;
        selectedState = state;
    }

    if (selectedCandidate == null)
    {
        Console.WriteLine("COD backfill validation could not find a candidate with deposit-date backfill in the available authorized history.");
        Console.WriteLine();
        return;
    }

    CodCommissionPreviewResult preview;
    try
    {
        preview = await payrollService.PreviewCodCommissionAsync(
            selectedCandidate.Year,
            selectedCandidate.Month,
            selectedCandidate.CityCode,
            auditUserId);
    }
    catch (MySqlException ex) when (IsLockWaitTimeout(ex))
    {
        bool hasCompositeDeleteIndex = await HasCodReturnShipmentDeleteIndexAsync(connection);
        Console.WriteLine("COD commission deposit-date backfill validation was blocked by a live database lock during rollback preview.");
        Console.WriteLine();
        Console.WriteLine($"City: {selectedCandidate.CityCode}");
        Console.WriteLine($"Period: {selectedCandidate.Year}-{selectedCandidate.Month:00}");
        Console.WriteLine($"Expected Backfill Basis: {selectedExpectedBackfillBasis}");
        Console.WriteLine($"Expected Backfill Candidates: {selectedExpectedBackfill}");
        Console.WriteLine($"Existing Stage Rows Before Preview: {selectedState.ConsignmentRows}");
        Console.WriteLine($"Existing Final Rows Before Preview: {selectedState.CommissionRows}");
        Console.WriteLine("Blocked Step: Legacy-equivalent staging preview while clearing/rebuilding COD rows.");
        Console.WriteLine($"Delete-Supporting Composite Index Present On cod_returnshipments: {(hasCompositeDeleteIndex ? "Yes" : "No")}");
        Console.WriteLine("Next Action: Retry on quieter test data or after active table locks clear.");
        Console.WriteLine();
        return;
    }

    int historicalBackfillRows = selectedCandidate.IsProcessed == 1
        ? (selectedHistoricalBackfill > 0
            ? selectedHistoricalBackfill
            : await GetHistoricalCodBackfillCountAsync(connection, selectedCandidate.Year, selectedCandidate.Month, selectedStations))
        : 0;

    bool externalParityMatch = preview.DepositDatesBackfilled == selectedExpectedBackfill;
    bool historicalParityMatch = selectedCandidate.IsProcessed == 1
        ? preview.DepositDatesBackfilled == historicalBackfillRows
        : true;
    bool stagedWithoutFinal = selectedState.ConsignmentRows > 0 && selectedState.CommissionRows == 0;

    Console.WriteLine("COD commission deposit-date backfill validation completed.");
    Console.WriteLine();
    Console.WriteLine($"City: {selectedCandidate.CityCode}");
    Console.WriteLine($"Period: {selectedCandidate.Year}-{selectedCandidate.Month:00}");
    Console.WriteLine($"Candidate Type: {(selectedCandidate.IsProcessed == 1 ? "Processed historical output" : "Unprocessed rollback preview")}");
    Console.WriteLine($"Window: {preview.FromDate:yyyy-MM-dd} -> {preview.ToDate:yyyy-MM-dd}");
    Console.WriteLine($"Expected Backfill Basis: {selectedExpectedBackfillBasis}");
    Console.WriteLine($"Expected Backfill Candidates: {selectedExpectedBackfill}");
    Console.WriteLine($"Preview Deposit Dates Backfilled: {preview.DepositDatesBackfilled}");
    Console.WriteLine($"External Source Match: {(selectedExpectedBackfillFromSource ? (externalParityMatch ? "Yes" : "No") : "Skipped (historical fallback)")}");
    Console.WriteLine($"Historical Backfill Rows: {(selectedCandidate.IsProcessed == 1 ? historicalBackfillRows.ToString(CultureInfo.InvariantCulture) : "N/A")}");
    Console.WriteLine($"Historical Backfill Match: {(selectedCandidate.IsProcessed == 1 ? (historicalParityMatch ? "Yes" : "No") : "N/A")}");
    Console.WriteLine($"Existing Stage Rows Before Preview: {selectedState.ConsignmentRows}");
    Console.WriteLine($"Existing Final Rows Before Preview: {selectedState.CommissionRows}");
    Console.WriteLine($"Staged Without Final Scenario: {(stagedWithoutFinal ? "Yes" : "No")}");
    Console.WriteLine($"Existing Consignments Skipped During Preview: {preview.ExistingConsignmentsSkipped}");
    Console.WriteLine($"Rollback Integrity Preserved: {(preview.RollbackIntegrityPreserved ? "Yes" : "No")}");

    if (stagedWithoutFinal)
    {
        Console.WriteLine("Legacy-Compatible Handling: Existing staged CNs are skipped and final rebuild only runs when new stage rows are created.");
    }

    Console.WriteLine();
}

static async Task RunCodCommissionPreviewAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting COD commission rollback preview...");
    Console.Out.Flush();

    var candidates = new List<CodCommissionPreviewCandidate>();

    if (int.TryParse(yearOverride, out int forcedYear)
        && int.TryParse(monthOverride, out int forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride))
    {
        candidates.Add(new CodCommissionPreviewCandidate
        {
            Year = forcedYear,
            Month = forcedMonth,
            CityCode = cityOverride.Trim()
        });
    }
    else
    {
        candidates = (await connection.QueryAsync<CodCommissionPreviewCandidate>(
            @"SELECT hc.Year, hc.Month, hc.City AS CityCode
              FROM hr_closeprocesses hc
              INNER JOIN lcs_user_location ul ON ul.city_code = hc.City AND ul.userid = @UserId
              WHERE STR_TO_DATE(CONCAT(hc.Year, '-', LPAD(hc.Month, 2, '0'), '-20'), '%Y-%m-%d') < CURDATE()
                AND NOT EXISTS (
                    SELECT 1
                    FROM hr_codcommission cc
                    WHERE cc.Year = hc.Year
                      AND cc.Month = hc.Month
                      AND cc.City = hc.City
                )
              GROUP BY hc.Year, hc.Month, hc.City
              ORDER BY hc.Year DESC, hc.Month DESC
              LIMIT 8",
            new { UserId = auditUserId })).ToList();
    }

    if (candidates.Count == 0)
    {
        Console.WriteLine("COD commission rollback preview skipped because no clean unprocessed city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    CodCommissionPreviewResult? selectedPreview = null;
    CodCommissionPreviewCandidate? selectedCandidate = null;
    var failures = new List<string>();

    foreach (var candidate in candidates)
    {
        try
        {
            Console.WriteLine($"Preview Candidate: {candidate.CityCode} | {candidate.Year}-{candidate.Month:00}");
            Console.Out.Flush();
            var preview = await payrollService.PreviewCodCommissionAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId);

            if (selectedPreview == null
                || preview.CommissionRowsInserted > selectedPreview.CommissionRowsInserted
                || (preview.CommissionRowsInserted == selectedPreview.CommissionRowsInserted
                    && preview.SourceRowsRetrieved > selectedPreview.SourceRowsRetrieved))
            {
                selectedPreview = preview;
                selectedCandidate = candidate;
            }

            if (preview.CommissionRowsInserted > 0)
            {
                break;
            }
        }
        catch (MySqlException ex) when (IsLockWaitTimeout(ex))
        {
            List<string> stationIds = await GetCodCommissionStationIdsAsync(connection, candidate.CityCode);
            CodCommissionStateSnapshot state = stationIds.Count > 0
                ? await LoadCodCommissionStateSnapshotAsync(connection, candidate.Year, candidate.Month, candidate.CityCode, stationIds)
                : new CodCommissionStateSnapshot();
            bool hasCompositeDeleteIndex = await HasCodReturnShipmentDeleteIndexAsync(connection);

            failures.Add(
                $"City: {candidate.CityCode} | Period: {candidate.Year}-{candidate.Month:00} | LOCK WAIT - Existing staged rows={state.ConsignmentRows}, final rows={state.CommissionRows}, cod_returnshipments delete index={(hasCompositeDeleteIndex ? "Yes" : "No")}");
        }
        catch (Exception ex)
        {
            failures.Add($"City: {candidate.CityCode} | Period: {candidate.Year}-{candidate.Month:00} | FAILED - {ex.Message}");
        }
    }

    if (selectedPreview == null || selectedCandidate == null)
    {
        Console.WriteLine("COD commission rollback preview could not complete on the available candidates.");

        foreach (var failure in failures.Take(3))
        {
            Console.WriteLine(failure);
        }

        Console.WriteLine();
        return;
    }

    bool windowMatchesLegacyCycle =
        selectedPreview.FromDate.Day == 21 &&
        selectedPreview.ToDate.Day == 20 &&
        selectedPreview.FromDate < selectedPreview.ToDate;

    Console.WriteLine("COD commission rollback preview completed.");
    Console.WriteLine();
    Console.WriteLine($"City: {selectedPreview.CityCode}");
    Console.WriteLine($"Period: {selectedPreview.Year}-{selectedPreview.Month:00}");
    Console.WriteLine($"Window: {selectedPreview.FromDate:yyyy-MM-dd} -> {selectedPreview.ToDate:yyyy-MM-dd}");
    Console.WriteLine($"21st-20th Window Preserved: {(windowMatchesLegacyCycle ? "Yes" : "No")}");
    Console.WriteLine($"Source Rows Retrieved: {selectedPreview.SourceRowsRetrieved}");
    Console.WriteLine($"Deposit Dates Backfilled: {selectedPreview.DepositDatesBackfilled}");
    Console.WriteLine($"Existing Consignments Skipped: {selectedPreview.ExistingConsignmentsSkipped}");
    Console.WriteLine($"Consignment Rows Inserted: {selectedPreview.ConsignmentRowsInserted}");
    Console.WriteLine($"Activity Rows Inserted: {selectedPreview.ActivityRowsInserted}");
    Console.WriteLine($"Duplicate Status Rows: {selectedPreview.DuplicateStatusRows}");
    Console.WriteLine($"Remarks Updated Rows: {selectedPreview.RemarksUpdatedRows}");
    Console.WriteLine($"Return Shipment Rows Inserted: {selectedPreview.ReturnShipmentRowsInserted}");
    Console.WriteLine($"Commission Rows Inserted: {selectedPreview.CommissionRowsInserted}");
    Console.WriteLine($"Generated COD Amount: {selectedPreview.GeneratedCodAmountTotal}");
    Console.WriteLine($"Generated Bonus: {selectedPreview.GeneratedBonusTotal}");
    Console.WriteLine($"Generated Deduction: {selectedPreview.GeneratedDeductionTotal}");
    Console.WriteLine($"Rollback Integrity Preserved: {(selectedPreview.RollbackIntegrityPreserved ? "Yes" : "No")}");

    if (failures.Count > 0)
    {
        Console.WriteLine($"Other Candidate Failures Encountered: {failures.Count}");
    }

    Console.WriteLine();
}

static async Task RunCodCommissionHistoricalAuditAsync(
    MySqlConnection connection,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting COD commission historical audit...");
    Console.Out.Flush();

    var candidates = new List<CodCommissionHistoricalCandidate>();

    if (int.TryParse(yearOverride, out int forcedYear)
        && int.TryParse(monthOverride, out int forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride))
    {
        candidates.Add(new CodCommissionHistoricalCandidate
        {
            Year = forcedYear,
            Month = forcedMonth,
            CityCode = cityOverride.Trim()
        });
    }
    else
    {
        candidates = (await connection.QueryAsync<CodCommissionHistoricalCandidate>(
            @"SELECT
                  cc.Year,
                  cc.Month,
                  cc.City AS CityCode,
                  COUNT(*) AS ActualRows
              FROM lcs_hr.hr_codcommission cc
              INNER JOIN lcs_user_location ul ON ul.city_code = cc.City AND ul.userid = @UserId
              GROUP BY cc.Year, cc.Month, cc.City
              HAVING COUNT(*) > 0
              ORDER BY cc.Year DESC, cc.Month DESC, COUNT(*) DESC
              LIMIT 6",
            new { UserId = auditUserId })).ToList();
    }

    if (candidates.Count == 0)
    {
        Console.WriteLine("COD commission historical audit skipped because no authorized processed city/month was found.");
        Console.WriteLine();
        return;
    }

    foreach (var candidate in candidates)
    {
        try
        {
            Console.WriteLine($"Historical Candidate: {candidate.CityCode} | {candidate.Year}-{candidate.Month:00}");
            Console.Out.Flush();
            List<string> stationIds = await GetCodCommissionStationIdsAsync(connection, candidate.CityCode);
            if (stationIds.Count == 0)
            {
                Console.WriteLine("Skipping historical candidate because no station mapping exists.");
                Console.Out.Flush();
                continue;
            }

            List<CodCommissionAuditRow> expectedRows = await LoadExpectedCodCommissionAuditRowsAsync(
                connection,
                candidate.Year,
                candidate.Month,
                candidate.CityCode,
                stationIds);

            if (expectedRows.Count == 0)
            {
                Console.WriteLine("Skipping historical candidate because no reusable staged output was found.");
                Console.Out.Flush();
                continue;
            }

            List<CodCommissionAuditRow> actualRows = (await connection.QueryAsync<CodCommissionAuditRow>(
                @"SELECT
                      Cour_id AS CourierId,
                      CnCount,
                      Commission AS CodAmount,
                      CODBonus AS Bonus,
                      CODDeduction AS Deduction
                  FROM lcs_hr.hr_codcommission
                  WHERE Year = @Year
                    AND Month = @Month
                    AND City = @CityCode
                  ORDER BY Cour_id;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    candidate.CityCode
                })).ToList();

            int duplicateCommissionGroups = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM (
                      SELECT Cour_id
                      FROM lcs_hr.hr_codcommission
                      WHERE Year = @Year
                        AND Month = @Month
                        AND City = @CityCode
                      GROUP BY Cour_id
                      HAVING COUNT(*) > 1
                  ) AS duplicate_rows;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    candidate.CityCode
                });

            int duplicateStatusRows = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM lcs_hr.hr_all_cod_consignment
                  WHERE Year = @Year
                    AND Month = @Month
                    AND Arivl_Dest IN @Stations
                    AND STATUS = 'X';",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    Stations = stationIds.ToArray()
                });

            int remarksRows = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM lcs_hr.hr_cod_consignments
                  WHERE Cyear = @Year
                    AND CMonth = @Month
                    AND Arivl_Dest IN @Stations
                    AND Remarks IS NOT NULL;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    Stations = stationIds.ToArray()
                });

            int returnShipmentRows = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM lcs_hr.cod_returnshipments
                  WHERE Year = @Year
                    AND Month = @Month
                    AND Arvl_Dest IN @Stations;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    Stations = stationIds.ToArray()
                });

            var expectedByCourier = expectedRows.ToDictionary(row => row.CourierId, StringComparer.OrdinalIgnoreCase);
            var actualByCourier = actualRows
                .GroupBy(row => row.CourierId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            CodCommissionAuditTrailSummary auditTrailSummary = await LoadCodCommissionAuditTrailSummaryAsync(
                connection,
                candidate.Year,
                candidate.Month,
                candidate.CityCode);

            var mismatchSamples = new List<string>();
            foreach (string courierId in expectedByCourier.Keys.Union(actualByCourier.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(static key => key))
            {
                bool hasExpected = expectedByCourier.TryGetValue(courierId, out var expectedRow);
                bool hasActual = actualByCourier.TryGetValue(courierId, out var actualRow);

                if (!hasExpected || !hasActual)
                {
                    mismatchSamples.Add($"Courier {courierId}: {(hasExpected ? "missing actual row" : "missing expected row")}");
                }
                else if (expectedRow!.CnCount != actualRow!.CnCount
                    || expectedRow.CodAmount != actualRow.CodAmount
                    || expectedRow.Bonus != actualRow.Bonus
                    || expectedRow.Deduction != actualRow.Deduction)
                {
                    mismatchSamples.Add(
                        $"Courier {courierId}: expected Cn={expectedRow.CnCount}, COD={expectedRow.CodAmount}, Bonus={expectedRow.Bonus}, Deduction={expectedRow.Deduction} but found Cn={actualRow.CnCount}, COD={actualRow.CodAmount}, Bonus={actualRow.Bonus}, Deduction={actualRow.Deduction}");
                }

                if (mismatchSamples.Count == 3)
                {
                    break;
                }
            }

            bool rowParityMatches = mismatchSamples.Count == 0;
            bool kpiTotalsDriftOnly =
                expectedRows.Count == actualRows.Count
                && expectedRows.Sum(static row => row.CodAmount) == actualRows.Sum(static row => row.CodAmount)
                && (expectedRows.Sum(static row => row.Bonus) != actualRows.Sum(static row => row.Bonus)
                    || expectedRows.Sum(static row => row.Deduction) != actualRows.Sum(static row => row.Deduction));

            Console.WriteLine("COD commission historical parity audit completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {candidate.CityCode}");
            Console.WriteLine($"Period: {candidate.Year}-{candidate.Month:00}");
            Console.WriteLine($"Station Count: {stationIds.Count}");
            Console.WriteLine($"Expected Commission Rows: {expectedRows.Count}");
            Console.WriteLine($"Actual Commission Rows: {actualRows.Count}");
            Console.WriteLine($"Expected COD Total: {expectedRows.Sum(static row => row.CodAmount)}");
            Console.WriteLine($"Actual COD Total: {actualRows.Sum(static row => row.CodAmount)}");
            Console.WriteLine($"Expected Bonus Total: {expectedRows.Sum(static row => row.Bonus)}");
            Console.WriteLine($"Actual Bonus Total: {actualRows.Sum(static row => row.Bonus)}");
            Console.WriteLine($"Expected Deduction Total: {expectedRows.Sum(static row => row.Deduction)}");
            Console.WriteLine($"Actual Deduction Total: {actualRows.Sum(static row => row.Deduction)}");
            Console.WriteLine($"Duplicate Commission Groups: {duplicateCommissionGroups}");
            Console.WriteLine($"Return Shipment Rows: {returnShipmentRows}");
            Console.WriteLine($"Duplicate Status Rows: {duplicateStatusRows}");
            Console.WriteLine($"Remarks Rows: {remarksRows}");
            Console.WriteLine($"Historical Row Parity Match: {(rowParityMatches ? "Yes" : "No")}");
            if (kpiTotalsDriftOnly && auditTrailSummary.UpdatedEntries > 0)
            {
                Console.WriteLine($"Audit Trail Updated Entries: {auditTrailSummary.UpdatedEntries}");
                Console.WriteLine($"Latest Post-Insert Update: {(auditTrailSummary.LatestUpdatedAt.HasValue ? auditTrailSummary.LatestUpdatedAt.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "Unknown")}");
                Console.WriteLine("Inference: COD KPI bonus/deduction was adjusted after the base hr_codcommission insert.");
            }

            foreach (var mismatch in mismatchSamples)
            {
                Console.WriteLine($"Mismatch: {mismatch}");
            }

            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"COD commission historical audit candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("COD commission historical audit could not find a candidate with reusable staged output.");
    Console.WriteLine();
}

static async Task RunReturnCodCommissionPreviewAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting Return COD commission rollback preview...");
    Console.Out.Flush();

    var candidates = new List<ReturnCodCommissionPreviewCandidate>();

    if (int.TryParse(yearOverride, out int forcedYear)
        && int.TryParse(monthOverride, out int forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride))
    {
        candidates.Add(new ReturnCodCommissionPreviewCandidate
        {
            Year = forcedYear,
            Month = forcedMonth,
            CityCode = cityOverride.Trim()
        });
    }
    else
    {
        candidates = (await connection.QueryAsync<ReturnCodCommissionPreviewCandidate>(
            @"WITH recent_periods AS (
                  SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 0 MONTH)) AS Year, MONTH(DATE_SUB(CURDATE(), INTERVAL 0 MONTH)) AS Month
                  UNION ALL
                  SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 1 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 1 MONTH))
                  UNION ALL
                  SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 2 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 2 MONTH))
                  UNION ALL
                  SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 3 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 3 MONTH))
                  UNION ALL
                  SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 4 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 4 MONTH))
                  UNION ALL
                  SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 5 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 5 MONTH))
              )
              SELECT DISTINCT
                  rp.Year,
                  rp.Month,
                  ul.city_code AS CityCode
              FROM recent_periods rp
              INNER JOIN lcs_user_location ul ON ul.userid = @UserId
              WHERE STR_TO_DATE(CONCAT(rp.Year, '-', LPAD(rp.Month, 2, '0'), '-20'), '%Y-%m-%d') < CURDATE()
                AND EXISTS (
                    SELECT 1
                    FROM hr_closeprocesses hc
                    WHERE hc.City = ul.city_code
                      AND hc.Year = CASE WHEN rp.Month = 1 THEN rp.Year - 1 ELSE rp.Year END
                      AND hc.Month = CASE WHEN rp.Month = 1 THEN 12 ELSE rp.Month - 1 END
                )
                AND NOT EXISTS (
                    SELECT 1
                    FROM hr_closeprocesses hc
                    WHERE hc.City = ul.city_code
                      AND hc.Year = rp.Year
                      AND hc.Month = rp.Month
                )
                AND NOT EXISTS (
                    SELECT 1
                    FROM lcs_hr.hr_codreturncommission rc
                    WHERE rc.ComYear = rp.Year
                      AND rc.ComMonth = rp.Month
                      AND rc.StationId IN (
                          SELECT DISTINCT lm.BStationId
                          FROM lcs_hr.hr_locationmapping lm
                          WHERE lm.GlLocationId IN (
                              SELECT l.LocationID
                              FROM lcs_setup.locations l
                              WHERE l.BILLINGCITYID = (
                                  SELECT c.station_id
                                  FROM lcs_hr.hr_city c
                                  WHERE c.Code = ul.city_code
                              )
                          )
                            AND lm.BStationId IS NOT NULL
                      )
                )
              ORDER BY rp.Year DESC, rp.Month DESC, ul.city_code
              LIMIT 24;",
            new { UserId = auditUserId })).ToList();
    }

    if (candidates.Count == 0)
    {
        Console.WriteLine("Return COD commission rollback preview skipped because no open authorized city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    ReturnCodCommissionPreviewResult? selectedPreview = null;
    ReturnCodCommissionPreviewCandidate? selectedCandidate = null;
    var failures = new List<string>();

    foreach (ReturnCodCommissionPreviewCandidate candidate in candidates)
    {
        try
        {
            Console.WriteLine($"Preview Candidate: {candidate.CityCode} | {candidate.Year}-{candidate.Month:00}");
            Console.Out.Flush();

            ReturnCodCommissionPreviewResult preview = await payrollService.PreviewReturnCodCommissionAsync(
                candidate.Year,
                candidate.Month,
                candidate.CityCode,
                auditUserId);

            if (selectedPreview == null
                || preview.ProcessRowsInserted > selectedPreview.ProcessRowsInserted
                || (preview.ProcessRowsInserted == selectedPreview.ProcessRowsInserted
                    && preview.SourceRowsRetrieved > selectedPreview.SourceRowsRetrieved))
            {
                selectedPreview = preview;
                selectedCandidate = candidate;
            }

            if (preview.ProcessRowsInserted > 0 || preview.CommissionRowsInserted > 0)
            {
                break;
            }
        }
        catch (Exception ex)
        {
            failures.Add($"City: {candidate.CityCode} | Period: {candidate.Year}-{candidate.Month:00} | FAILED - {ex.Message}");
        }
    }

    if (selectedPreview == null || selectedCandidate == null)
    {
        Console.WriteLine("Return COD commission rollback preview could not complete on the available candidates.");

        foreach (string failure in failures.Take(3))
        {
            Console.WriteLine(failure);
        }

        Console.WriteLine();
        return;
    }

    bool windowMatchesLegacyCycle =
        selectedPreview.FromDate.Day == 21 &&
        selectedPreview.ToDate.Day == 20 &&
        selectedPreview.FromDate < selectedPreview.ToDate;

    Console.WriteLine("Return COD commission rollback preview completed.");
    Console.WriteLine();
    Console.WriteLine($"City: {selectedPreview.CityCode}");
    Console.WriteLine($"Period: {selectedPreview.Year}-{selectedPreview.Month:00}");
    Console.WriteLine($"Window: {selectedPreview.FromDate:yyyy-MM-dd} -> {selectedPreview.ToDate:yyyy-MM-dd}");
    Console.WriteLine($"21st-20th Window Preserved: {(windowMatchesLegacyCycle ? "Yes" : "No")}");
    Console.WriteLine($"Station Count: {selectedPreview.StationCount}");
    Console.WriteLine($"Location Count: {selectedPreview.LocationCount}");
    Console.WriteLine($"Source Rows Retrieved: {selectedPreview.SourceRowsRetrieved}");
    Console.WriteLine($"Grouped Rows Generated: {selectedPreview.GroupedRowsGenerated}");
    Console.WriteLine($"Consignment Rows Inserted: {selectedPreview.ConsignmentRowsInserted}");
    Console.WriteLine($"Commission Rows Inserted: {selectedPreview.CommissionRowsInserted}");
    Console.WriteLine($"Process Rows Inserted: {selectedPreview.ProcessRowsInserted}");
    Console.WriteLine($"Generated Process Amount Total: {selectedPreview.GeneratedProcessAmountTotal}");
    Console.WriteLine($"Rollback Integrity Preserved: {(selectedPreview.RollbackIntegrityPreserved ? "Yes" : "No")}");

    if (failures.Count > 0)
    {
        Console.WriteLine($"Other Candidate Failures Encountered: {failures.Count}");
    }

    Console.WriteLine();
}

static async Task RunReturnCodCommissionHistoricalAuditAsync(
    MySqlConnection connection,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting Return COD commission historical audit...");
    Console.Out.Flush();

    var candidates = new List<ReturnCodCommissionHistoricalCandidate>();

    if (int.TryParse(yearOverride, out int forcedYear)
        && int.TryParse(monthOverride, out int forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride))
    {
        candidates.Add(new ReturnCodCommissionHistoricalCandidate
        {
            Year = forcedYear,
            Month = forcedMonth,
            CityCode = cityOverride.Trim()
        });
    }
    else
    {
        candidates = (await connection.QueryAsync<ReturnCodCommissionHistoricalCandidate>(
            @"SELECT
                  rc.ComYear AS Year,
                  rc.ComMonth AS Month,
                  c.Code AS CityCode,
                  COUNT(DISTINCT CONCAT(rc.StationId, '|', rc.CourierId, '|', rc.RateID)) AS ActualRows
              FROM lcs_hr.hr_codreturncommission rc
              INNER JOIN lcs_hr.hr_locationmapping lm ON lm.BStationId = rc.StationId
              INNER JOIN lcs_setup.locations l ON l.LocationID = lm.GlLocationId
              INNER JOIN lcs_hr.hr_city c ON c.station_id = l.BILLINGCITYID
              INNER JOIN lcs_user_location ul ON ul.city_code = c.Code AND ul.userid = @UserId
              GROUP BY rc.ComYear, rc.ComMonth, c.Code
              HAVING COUNT(*) > 0
              ORDER BY rc.ComYear DESC, rc.ComMonth DESC, ActualRows DESC
              LIMIT 8;",
            new { UserId = auditUserId })).ToList();
    }

    if (candidates.Count == 0)
    {
        Console.WriteLine("Return COD commission historical audit skipped because no authorized processed city/month was found.");
        Console.WriteLine();
        return;
    }

    foreach (ReturnCodCommissionHistoricalCandidate candidate in candidates)
    {
        try
        {
            Console.WriteLine($"Historical Candidate: {candidate.CityCode} | {candidate.Year}-{candidate.Month:00}");
            Console.Out.Flush();

            List<string> stationIds = await GetCodCommissionStationIdsAsync(connection, candidate.CityCode);
            if (stationIds.Count == 0)
            {
                Console.WriteLine("Skipping historical candidate because no station mapping exists.");
                Console.Out.Flush();
                continue;
            }

            List<int> locationIds = await GetLocationIdsByStationsAsync(connection, stationIds);
            if (locationIds.Count == 0)
            {
                Console.WriteLine("Skipping historical candidate because no location mapping exists.");
                Console.Out.Flush();
                continue;
            }

            List<ReturnCodCommissionAuditRow> expectedCommissionRows = await LoadExpectedReturnCodCommissionAuditRowsAsync(
                connection,
                candidate.Year,
                candidate.Month,
                stationIds);

            if (expectedCommissionRows.Count == 0)
            {
                Console.WriteLine("Skipping historical candidate because no staged return-COD rows were found.");
                Console.Out.Flush();
                continue;
            }

            List<ReturnCodCommissionAuditRow> actualCommissionRows = (await connection.QueryAsync<ReturnCodCommissionAuditRow>(
                @"SELECT
                      StationId,
                      CourierId,
                      RateID AS RateId,
                      No_Of_Shipment AS NoOfShipment,
                      No_Of_Pieces AS NoOfPieces,
                      TotalCommission
                  FROM lcs_hr.hr_codreturncommission
                  WHERE ComYear = @Year
                    AND ComMonth = @Month
                    AND StationId IN @Stations
                  ORDER BY StationId, CourierId, RateID;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    Stations = stationIds.ToArray()
                })).ToList();

            List<string> courierIds = actualCommissionRows
                .Select(static row => row.CourierId)
                .Where(static item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (courierIds.Count == 0)
            {
                Console.WriteLine("Skipping historical candidate because no courier rows were found in persisted return-COD commission data.");
                Console.Out.Flush();
                continue;
            }

            DateTime referenceDate = await ResolveReturnCodAuditReferenceDateAsync(
                connection,
                candidate.Year,
                candidate.Month,
                locationIds,
                courierIds);

            List<ReturnCodProcessAuditRow> expectedProcessRows = await LoadExpectedReturnCodProcessAuditRowsAsync(
                connection,
                candidate.Year,
                candidate.Month,
                candidate.CityCode,
                referenceDate);

            List<ReturnCodProcessAuditRow> actualProcessRows = (await connection.QueryAsync<ReturnCodProcessAuditRow>(
                @"SELECT
                      GlLocationId,
                      CourierID AS CourierId,
                      RateId,
                      OleCommission AS TotalAmt
                  FROM lcs_hr.hr_codreturncommissionprocess
                  WHERE Year = @Year
                    AND Month = @Month
                    AND GlLocationId IN @LocationIds
                    AND CourierID IN @CourierIds
                    AND RateId IN (100,101,102,103)
                  ORDER BY GlLocationId, CourierID, RateId, OleCommission;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    LocationIds = locationIds.ToArray(),
                    CourierIds = courierIds.ToArray()
                })).ToList();

            int consignmentRows = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM lcs_hr.hr_codreturn_consignments
                  WHERE Year = @Year
                    AND Month = @Month
                    AND Station_id IN @Stations;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    Stations = stationIds.ToArray()
                });

            int duplicateCommissionGroups = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM (
                      SELECT StationId, CourierId, RateID
                      FROM lcs_hr.hr_codreturncommission
                      WHERE ComYear = @Year
                        AND ComMonth = @Month
                        AND StationId IN @Stations
                      GROUP BY StationId, CourierId, RateID
                      HAVING COUNT(*) > 1
                  ) AS duplicate_rows;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    Stations = stationIds.ToArray()
                });

            int duplicateProcessGroups = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM (
                      SELECT GlLocationId, CourierID, RateId
                      FROM lcs_hr.hr_codreturncommissionprocess
                      WHERE Year = @Year
                        AND Month = @Month
                        AND GlLocationId IN @LocationIds
                        AND RateId IN (100,101,102,103)
                      GROUP BY GlLocationId, CourierID, RateId
                      HAVING COUNT(*) > 1
                  ) AS duplicate_rows;",
                new
                {
                    candidate.Year,
                    candidate.Month,
                    LocationIds = locationIds.ToArray()
                });

            Dictionary<string, int> expectedCommissionMap = BuildMultiplicityMap(
                expectedCommissionRows,
                static row => string.Join(
                    "|",
                    row.StationId,
                    row.CourierId,
                    row.RateId.ToString(CultureInfo.InvariantCulture),
                    row.NoOfShipment.ToString(CultureInfo.InvariantCulture),
                    row.NoOfPieces.ToString(CultureInfo.InvariantCulture),
                    row.TotalCommission.ToString("0.####", CultureInfo.InvariantCulture)));

            Dictionary<string, int> actualCommissionMap = BuildMultiplicityMap(
                actualCommissionRows,
                static row => string.Join(
                    "|",
                    row.StationId,
                    row.CourierId,
                    row.RateId.ToString(CultureInfo.InvariantCulture),
                    row.NoOfShipment.ToString(CultureInfo.InvariantCulture),
                    row.NoOfPieces.ToString(CultureInfo.InvariantCulture),
                    row.TotalCommission.ToString("0.####", CultureInfo.InvariantCulture)));

            List<string> commissionMismatchSamples = GetMultiplicityMismatchSamples(
                expectedCommissionMap,
                actualCommissionMap,
                FormatReturnCodCommissionAuditKey);

            Dictionary<string, int> expectedProcessMap = BuildMultiplicityMap(
                expectedProcessRows,
                static row => string.Join(
                    "|",
                    row.GlLocationId.ToString(CultureInfo.InvariantCulture),
                    row.CourierId,
                    row.RateId.ToString(CultureInfo.InvariantCulture),
                    row.TotalAmt.ToString("0.####", CultureInfo.InvariantCulture)));

            Dictionary<string, int> actualProcessMap = BuildMultiplicityMap(
                actualProcessRows,
                static row => string.Join(
                    "|",
                    row.GlLocationId.ToString(CultureInfo.InvariantCulture),
                    row.CourierId,
                    row.RateId.ToString(CultureInfo.InvariantCulture),
                    row.TotalAmt.ToString("0.####", CultureInfo.InvariantCulture)));

            List<string> processMismatchSamples = GetMultiplicityMismatchSamples(
                expectedProcessMap,
                actualProcessMap,
                FormatReturnCodProcessAuditKey);

            Dictionary<string, int> expectedProcessAmountMap = BuildMultiplicityMap(
                expectedProcessRows,
                static row => string.Join(
                    "|",
                    row.CourierId,
                    row.RateId.ToString(CultureInfo.InvariantCulture),
                    row.TotalAmt.ToString("0.####", CultureInfo.InvariantCulture)));

            Dictionary<string, int> actualProcessAmountMap = BuildMultiplicityMap(
                actualProcessRows,
                static row => string.Join(
                    "|",
                    row.CourierId,
                    row.RateId.ToString(CultureInfo.InvariantCulture),
                    row.TotalAmt.ToString("0.####", CultureInfo.InvariantCulture)));

            bool commissionParityMatches = commissionMismatchSamples.Count == 0;
            bool processParityMatches = processMismatchSamples.Count == 0;
            bool processAmountParityMatches = !GetMultiplicityMismatchSamples(
                expectedProcessAmountMap,
                actualProcessAmountMap,
                static key => key).Any();

            Console.WriteLine("Return COD commission historical parity audit completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {candidate.CityCode}");
            Console.WriteLine($"Period: {candidate.Year}-{candidate.Month:00}");
            Console.WriteLine($"Historical Reference Date: {referenceDate:yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine($"Station Count: {stationIds.Count}");
            Console.WriteLine($"Location Count: {locationIds.Count}");
            Console.WriteLine($"Consignment Rows: {consignmentRows}");
            Console.WriteLine($"Expected Commission Rows: {expectedCommissionRows.Count}");
            Console.WriteLine($"Actual Commission Rows: {actualCommissionRows.Count}");
            Console.WriteLine($"Expected Commission Total: {expectedCommissionRows.Sum(static row => row.TotalCommission)}");
            Console.WriteLine($"Actual Commission Total: {actualCommissionRows.Sum(static row => row.TotalCommission)}");
            Console.WriteLine($"Expected Process Rows: {expectedProcessRows.Count}");
            Console.WriteLine($"Actual Process Rows: {actualProcessRows.Count}");
            Console.WriteLine($"Expected Process Total: {expectedProcessRows.Sum(static row => row.TotalAmt)}");
            Console.WriteLine($"Actual Process Total: {actualProcessRows.Sum(static row => row.TotalAmt)}");
            Console.WriteLine($"Duplicate Commission Groups: {duplicateCommissionGroups}");
            Console.WriteLine($"Duplicate Process Groups: {duplicateProcessGroups}");
            Console.WriteLine($"Commission Row Parity Match: {(commissionParityMatches ? "Yes" : "No")}");
            Console.WriteLine($"Process Row Parity Match: {(processParityMatches ? "Yes" : "No")}");
            Console.WriteLine($"Process Amount Parity Match (Location-Agnostic): {(processAmountParityMatches ? "Yes" : "No")}");

            if (!processParityMatches && processAmountParityMatches)
            {
                Console.WriteLine("Process Drift Note: Courier/rate/amount rows still match, but current employee-location mapping differs from the historical persisted GlLocationId.");
            }

            foreach (string mismatch in commissionMismatchSamples)
            {
                Console.WriteLine($"Commission Mismatch: {mismatch}");
            }

            foreach (string mismatch in processMismatchSamples)
            {
                Console.WriteLine($"Process Mismatch: {mismatch}");
            }

            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Return COD commission historical audit candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("Return COD commission historical audit could not find a candidate with reusable staged output.");
    Console.WriteLine();
}

static async Task RunCashCommissionPreviewAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting Cash commission rollback preview...");
    Console.Out.Flush();

    var candidates = await LoadOpenCommissionCandidatesAsync(connection, auditUserId, yearOverride, monthOverride, cityOverride);
    if (candidates.Count == 0)
    {
        Console.WriteLine("Cash commission rollback preview skipped because no open authorized city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    foreach (var candidate in candidates)
    {
        try
        {
            CashCommissionPreviewResult preview = await payrollService.PreviewCashCommissionAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId);
            Console.WriteLine("Cash commission rollback preview completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {preview.CityCode}");
            Console.WriteLine($"Period: {preview.Year}-{preview.Month:00}");
            Console.WriteLine($"Window: {preview.FromDate:yyyy-MM-dd} -> {preview.ToDate:yyyy-MM-dd}");
            Console.WriteLine($"Station Count: {preview.StationCount}");
            Console.WriteLine($"Cash Source Rows: {preview.CashSourceRowsRetrieved}");
            Console.WriteLine($"VAS Source Rows: {preview.VasSourceRowsRetrieved}");
            Console.WriteLine($"Cash Rows Inserted: {preview.CashRowsInserted}");
            Console.WriteLine($"VAS Rows Inserted: {preview.VasRowsInserted}");
            Console.WriteLine($"Acknowledgment Rows Inserted: {preview.AcknowledgmentRowsInserted}");
            Console.WriteLine($"Rollback Integrity Preserved: {(preview.RollbackIntegrityPreserved ? "Yes" : "No")}");
            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Cash preview candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("Cash commission rollback preview could not complete on the available candidates.");
    Console.WriteLine();
}

static async Task RunCashCommissionAuditAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting Cash commission historical audit...");
    Console.Out.Flush();

    var candidates = await LoadHistoricalCashAuditCandidatesAsync(connection, yearOverride, monthOverride, cityOverride);
    if (candidates.Count == 0)
    {
        Console.WriteLine("Cash commission historical audit skipped because no processed city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    foreach (var candidate in candidates)
    {
        try
        {
            CashCommissionAuditResult audit = await payrollService.AuditCashCommissionAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId);
            Console.WriteLine("Cash commission historical audit completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {audit.CityCode}");
            Console.WriteLine($"Period: {audit.Year}-{audit.Month:00}");
            Console.WriteLine($"Window: {audit.FromDate:yyyy-MM-dd} -> {audit.ToDate:yyyy-MM-dd}");
            Console.WriteLine($"Station Count: {audit.StationCount}");
            Console.WriteLine($"Historical/Generated Cash Rows: {audit.HistoricalCashRows}/{audit.GeneratedCashRows}");
            Console.WriteLine($"Historical/Generated Cash Distinct CN: {audit.HistoricalCashDistinctCn}/{audit.GeneratedCashDistinctCn}");
            Console.WriteLine($"Historical/Generated Cash Duplicate Groups: {audit.HistoricalCashDuplicateGroups}/{audit.GeneratedCashDuplicateGroups}");
            Console.WriteLine($"Historical/Generated Cash Total Commission: {audit.HistoricalCashTotalCommission}/{audit.GeneratedCashTotalCommission}");
            Console.WriteLine($"Historical/Generated VAS Rows: {audit.HistoricalVasRows}/{audit.GeneratedVasRows}");
            Console.WriteLine($"Historical/Generated VAS Distinct CN: {audit.HistoricalVasDistinctCn}/{audit.GeneratedVasDistinctCn}");
            Console.WriteLine($"Historical/Generated VAS Duplicate Groups: {audit.HistoricalVasDuplicateGroups}/{audit.GeneratedVasDuplicateGroups}");
            Console.WriteLine($"Historical/Generated VAS Total Incentive: {audit.HistoricalVasTotalIncentive}/{audit.GeneratedVasTotalIncentive}");
            PrintAuditDiffSummary("Cash Row Diff", audit.CashRowDiff);
            PrintAuditDiffSummary("VAS Row Diff", audit.VasRowDiff);
            Console.WriteLine($"Historical Parity Match: {(audit.HistoricalParityMatch ? "Yes" : "No")}");
            Console.WriteLine($"Rollback Integrity Preserved: {(audit.RollbackIntegrityPreserved ? "Yes" : "No")}");
            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Cash audit candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("Cash commission historical audit could not complete on the available candidates.");
    Console.WriteLine();
}

static async Task RunCashVasSourceAuditAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride,
    string? cnLimitOverride)
{
    Console.WriteLine("Starting Cash VAS source audit...");
    Console.Out.Flush();

    var candidates = await LoadHistoricalCashAuditCandidatesAsync(connection, yearOverride, monthOverride, cityOverride);
    if (candidates.Count == 0)
    {
        Console.WriteLine("Cash VAS source audit skipped because no processed city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    int cnLimit = int.TryParse(cnLimitOverride, out int parsedCnLimit) ? parsedCnLimit : 50;

    foreach (var candidate in candidates)
    {
        try
        {
            CashVasSourceAuditResult audit = await payrollService.AuditCashVasSourceAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId, cnLimit);
            Console.WriteLine("Cash VAS source audit completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {audit.CityCode}");
            Console.WriteLine($"Period: {audit.Year}-{audit.Month:00}");
            Console.WriteLine($"Window: {audit.FromDate:yyyy-MM-dd} -> {audit.ToDate:yyyy-MM-dd}");
            Console.WriteLine($"Station Count: {audit.StationCount}");
            Console.WriteLine($"Requested CN Sample: {audit.RequestedCnCount}");
            Console.WriteLine($"Historical/Current VAS Rows: {audit.HistoricalRows}/{audit.CurrentRows}");
            Console.WriteLine($"Historical/Current VAS Total Incentive: {audit.HistoricalTotalIncentive}/{audit.CurrentTotalIncentive}");
            PrintAuditDiffSummary("VAS Source Diff", audit.VasRowDiff);
            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Cash VAS source audit candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("Cash VAS source audit could not complete on the available candidates.");
    Console.WriteLine();
}

static async Task RunOverLandCommissionPreviewAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting OverLand commission rollback preview...");
    Console.Out.Flush();

    var candidates = await LoadOpenCommissionCandidatesAsync(connection, auditUserId, yearOverride, monthOverride, cityOverride, excludeExistingOle: true);
    if (candidates.Count == 0)
    {
        Console.WriteLine("OverLand commission rollback preview skipped because no open authorized city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    foreach (var candidate in candidates)
    {
        try
        {
            OverLandCommissionPreviewResult preview = await payrollService.PreviewOverLandCommissionAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId);
            Console.WriteLine("OverLand commission rollback preview completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {preview.CityCode}");
            Console.WriteLine($"Period: {preview.Year}-{preview.Month:00}");
            Console.WriteLine($"Window: {preview.FromDate:yyyy-MM-dd} -> {preview.ToDate:yyyy-MM-dd}");
            Console.WriteLine($"Station Count: {preview.StationCount}");
            Console.WriteLine($"Location Count: {preview.LocationCount}");
            Console.WriteLine($"OLE Source Rows: {preview.OleSourceRowsRetrieved}");
            Console.WriteLine($"RBI Source Rows: {preview.RbiSourceRowsRetrieved}");
            Console.WriteLine($"OLE Rows Inserted: {preview.OleRowsInserted}");
            Console.WriteLine($"RBI Rows Inserted: {preview.RbiRowsInserted}");
            Console.WriteLine($"Process Rows Inserted: {preview.ProcessRowsInserted}");
            Console.WriteLine($"Generated Process Amount Total: {preview.GeneratedProcessAmountTotal}");
            Console.WriteLine($"Rollback Integrity Preserved: {(preview.RollbackIntegrityPreserved ? "Yes" : "No")}");
            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"OverLand preview candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("OverLand commission rollback preview could not complete on the available candidates.");
    Console.WriteLine();
}

static async Task RunOverLandSourceAuditAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting OverLand source audit...");
    Console.Out.Flush();

    var candidates = await LoadHistoricalOverLandAuditCandidatesAsync(connection, yearOverride, monthOverride, cityOverride);
    if (candidates.Count == 0)
    {
        Console.WriteLine("OverLand source audit skipped because no processed city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    foreach (var candidate in candidates)
    {
        try
        {
            OverLandSourceAuditResult audit = await payrollService.AuditOverLandSourceAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId);
            Console.WriteLine("OverLand source audit completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {audit.CityCode}");
            Console.WriteLine($"Period: {audit.Year}-{audit.Month:00}");
            Console.WriteLine($"Window: {audit.FromDate:yyyy-MM-dd} -> {audit.ToDate:yyyy-MM-dd}");
            Console.WriteLine($"Station Count: {audit.StationCount}");
            Console.WriteLine($"Historical/Current OLE Rows: {audit.HistoricalOleRows}/{audit.CurrentOleRows}");
            Console.WriteLine($"Historical/Current OLE Weight Total: {audit.HistoricalOleWeightTotal}/{audit.CurrentOleWeightTotal}");
            Console.WriteLine($"Historical/Current RBI Rows: {audit.HistoricalRbiRows}/{audit.CurrentRbiRows}");
            Console.WriteLine($"Historical/Current RBI Final Incentive Total: {audit.HistoricalRbiFinalIncentiveTotal}/{audit.CurrentRbiFinalIncentiveTotal}");
            PrintAuditDiffSummary("OLE Source Diff", audit.OleRowDiff);
            PrintAuditDiffSummary("RBI Source Diff", audit.RbiRowDiff);
            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"OverLand source audit candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("OverLand source audit could not complete on the available candidates.");
    Console.WriteLine();
}

static async Task RunOverLandCommissionAuditAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    Console.WriteLine("Starting OverLand commission historical audit...");
    Console.Out.Flush();

    var candidates = await LoadHistoricalOverLandAuditCandidatesAsync(connection, yearOverride, monthOverride, cityOverride);
    if (candidates.Count == 0)
    {
        Console.WriteLine("OverLand commission historical audit skipped because no processed city/month candidate was found.");
        Console.WriteLine();
        return;
    }

    foreach (var candidate in candidates)
    {
        try
        {
            OverLandCommissionAuditResult audit = await payrollService.AuditOverLandCommissionAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId);
            Console.WriteLine("OverLand commission historical audit completed.");
            Console.WriteLine();
            Console.WriteLine($"City: {audit.CityCode}");
            Console.WriteLine($"Period: {audit.Year}-{audit.Month:00}");
            Console.WriteLine($"Window: {audit.FromDate:yyyy-MM-dd} -> {audit.ToDate:yyyy-MM-dd}");
            Console.WriteLine($"Station Count: {audit.StationCount}");
            Console.WriteLine($"Location Count: {audit.LocationCount}");
            Console.WriteLine($"Historical/Generated OLE Rows: {audit.HistoricalOleRows}/{audit.GeneratedOleRows}");
            Console.WriteLine($"Historical/Generated OLE Weight Total: {audit.HistoricalOleWeightTotal}/{audit.GeneratedOleWeightTotal}");
            Console.WriteLine($"Historical/Generated OLE Duplicate Groups: {audit.HistoricalOleDuplicateGroups}/{audit.GeneratedOleDuplicateGroups}");
            Console.WriteLine($"Historical/Generated RBI Rows: {audit.HistoricalRbiRows}/{audit.GeneratedRbiRows}");
            Console.WriteLine($"Historical/Generated RBI Final Incentive Total: {audit.HistoricalRbiFinalIncentiveTotal}/{audit.GeneratedRbiFinalIncentiveTotal}");
            Console.WriteLine($"Historical/Generated Process Rows: {audit.HistoricalProcessRows}/{audit.GeneratedProcessRows}");
            Console.WriteLine($"Historical/Generated Process Amount Total: {audit.HistoricalProcessAmountTotal}/{audit.GeneratedProcessAmountTotal}");
            Console.WriteLine($"Historical/Generated Process Duplicate Groups: {audit.HistoricalProcessDuplicateGroups}/{audit.GeneratedProcessDuplicateGroups}");
            PrintAuditDiffSummary("OLE Raw Diff", audit.OleRowDiff);
            PrintAuditDiffSummary("RBI Detail Diff", audit.RbiRowDiff);
            PrintAuditDiffSummary("Process Diff", audit.ProcessRowDiff);
            Console.WriteLine($"Historical Parity Match: {(audit.HistoricalParityMatch ? "Yes" : "No")}");
            Console.WriteLine($"Rollback Integrity Preserved: {(audit.RollbackIntegrityPreserved ? "Yes" : "No")}");
            Console.WriteLine();
            return;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"OverLand audit candidate {candidate.CityCode} {candidate.Year}-{candidate.Month:00} FAILED - {ex.Message}");
            Console.WriteLine();
        }
    }

    Console.WriteLine("OverLand commission historical audit could not complete on the available candidates.");
    Console.WriteLine();
}

static void PrintAuditDiffSummary(string title, AuditDiffSummary diff)
{
    if (diff.HistoricalOnlyCount == 0
        && diff.GeneratedOnlyCount == 0
        && diff.ValueMismatchCount == 0)
    {
        Console.WriteLine($"{title}: no row-level differences.");
        return;
    }

    Console.WriteLine($"{title}: HistoricalOnly={diff.HistoricalOnlyCount}, GeneratedOnly={diff.GeneratedOnlyCount}, ValueMismatch={diff.ValueMismatchCount}");

    foreach (string sample in diff.HistoricalOnlySamples)
    {
        Console.WriteLine($"  HIST ONLY: {sample}");
    }

    foreach (string sample in diff.GeneratedOnlySamples)
    {
        Console.WriteLine($"  GEN ONLY: {sample}");
    }

    foreach (string sample in diff.ValueMismatchSamples)
    {
        Console.WriteLine($"  VALUE DIFF: {sample}");
    }
}

static async Task<List<CommissionPreviewCandidate>> LoadOpenCommissionCandidatesAsync(
    MySqlConnection connection,
    string auditUserId,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride,
    bool excludeExistingOle = false)
{
    if (int.TryParse(yearOverride, out int forcedYear)
        && int.TryParse(monthOverride, out int forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride))
    {
        return new List<CommissionPreviewCandidate>
        {
            new()
            {
                Year = forcedYear,
                Month = forcedMonth,
                CityCode = cityOverride.Trim()
            }
        };
    }

    var candidates = (await connection.QueryAsync<CommissionPreviewCandidate>(
        @"WITH recent_periods AS (
              SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 0 MONTH)) AS Year, MONTH(DATE_SUB(CURDATE(), INTERVAL 0 MONTH)) AS Month
              UNION ALL SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 1 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 1 MONTH))
              UNION ALL SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 2 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 2 MONTH))
              UNION ALL SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 3 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 3 MONTH))
              UNION ALL SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 4 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 4 MONTH))
              UNION ALL SELECT YEAR(DATE_SUB(CURDATE(), INTERVAL 5 MONTH)), MONTH(DATE_SUB(CURDATE(), INTERVAL 5 MONTH))
          )
          SELECT DISTINCT rp.Year, rp.Month, ul.city_code AS CityCode
          FROM recent_periods rp
          INNER JOIN lcs_user_location ul ON ul.userid = @UserId
          WHERE STR_TO_DATE(CONCAT(rp.Year, '-', LPAD(rp.Month, 2, '0'), '-20'), '%Y-%m-%d') < CURDATE()
            AND EXISTS (
                SELECT 1
                FROM hr_closeprocesses hc
                WHERE hc.City = ul.city_code
                  AND hc.Year = CASE WHEN rp.Month = 1 THEN rp.Year - 1 ELSE rp.Year END
                  AND hc.Month = CASE WHEN rp.Month = 1 THEN 12 ELSE rp.Month - 1 END
            )
            AND NOT EXISTS (
                SELECT 1
                FROM hr_closeprocesses hc
                WHERE hc.City = ul.city_code
                  AND hc.Year = rp.Year
                  AND hc.Month = rp.Month
            )
            AND (
                @ExcludeExistingOle = 0 OR NOT EXISTS (
                    SELECT 1
                    FROM lcs_hr.hr_olecommission oc
                    WHERE oc.ComYear = rp.Year
                      AND oc.ComMonth = rp.Month
                      AND oc.StationId IN (
                          SELECT DISTINCT lm.BStationId
                          FROM lcs_hr.hr_locationmapping lm
                          WHERE lm.GlLocationId IN (
                              SELECT l.LocationID
                              FROM lcs_setup.locations l
                              WHERE l.BILLINGCITYID = (
                                  SELECT c.station_id
                                  FROM lcs_hr.hr_city c
                                  WHERE c.Code = ul.city_code
                              )
                          )
                            AND lm.BStationId IS NOT NULL
                      )
                )
            )
          ORDER BY rp.Year DESC, rp.Month DESC, ul.city_code
          LIMIT 24;",
        new
        {
            UserId = auditUserId,
            ExcludeExistingOle = excludeExistingOle ? 1 : 0
        })).ToList();

    return candidates;
}

static async Task RunCommissionCandidateDiscoveryAsync(
    MySqlConnection connection,
    IConfiguration configuration,
    string auditUserId)
{
    List<CommissionPreviewCandidate> candidates = await LoadOpenCommissionCandidatesAsync(connection, auditUserId, null, null, null);
    if (candidates.Count == 0)
    {
        Console.WriteLine("Commission candidate discovery found no open authorized city/month candidates.");
        Console.WriteLine();
        return;
    }

    candidates = candidates
        .OrderByDescending(static item => item.Year)
        .ThenByDescending(static item => item.Month)
        .ThenBy(static item => item.CityCode)
        .Take(8)
        .ToList();

    List<CommissionCandidateEstimate> estimates = new();
    foreach (CommissionPreviewCandidate candidate in candidates)
    {
        List<string> stationIds = (await connection.QueryAsync<string>(
            @"SELECT DISTINCT lm.BStationId
              FROM lcs_hr.hr_locationmapping lm
              WHERE lm.GlLocationId IN (
                  SELECT l.LocationID
                  FROM lcs_setup.locations l
                  WHERE l.BILLINGCITYID = (
                      SELECT c.station_id
                      FROM lcs_hr.hr_city c
                      WHERE c.Code = @CityCode
                  )
              )
              AND lm.BStationId IS NOT NULL;",
            new { candidate.CityCode })).ToList();

        if (stationIds.Count == 0)
        {
            continue;
        }

        DateTime startDate = new DateTime(candidate.Year, candidate.Month, 21).AddMonths(-1);
        DateTime endDate = new DateTime(candidate.Year, candidate.Month, 20);
        string period = $"{candidate.Year}-{candidate.Month:00}";

        int existingCashRows = await connection.ExecuteScalarAsync<int>(
            @"SELECT COUNT(*)
              FROM lcs_hr.hr_cash_consignments
              WHERE Station_id IN @Stations
                AND billing_date BETWEEN @StartDate AND @EndDate;",
            new { StartDate = startDate, EndDate = endDate, Stations = stationIds.ToArray() },
            commandTimeout: int.MaxValue);

        int existingVasRows = await connection.ExecuteScalarAsync<int>(
            @"SELECT COUNT(*)
              FROM lcs_hr.hr_vas_incentive_detail
              WHERE Station_Id IN @Stations
                AND Delivery_Date BETWEEN @StartDate AND @EndDate;",
            new { StartDate = startDate, EndDate = endDate, Stations = stationIds.ToArray() },
            commandTimeout: int.MaxValue);

        int existingOleRows = await connection.ExecuteScalarAsync<int>(
            @"SELECT COUNT(*)
              FROM hr_olecommission
              WHERE ComYear = @Year
                AND ComMonth = @Month
                AND StationId IN @Stations;",
            new { candidate.Year, candidate.Month, Stations = stationIds.ToArray() },
            commandTimeout: int.MaxValue);

        int existingOleProcessRows = await connection.ExecuteScalarAsync<int>(
            @"SELECT COUNT(*)
              FROM hr_olecommissionprocess
              WHERE Year = @Year
                AND Month = @Month
                AND GlLocationId IN (
                    SELECT DISTINCT GlLocationId
                    FROM lcs_hr.hr_locationmapping
                    WHERE BStationId IN @Stations
                );",
            new { candidate.Year, candidate.Month, Stations = stationIds.ToArray() },
            commandTimeout: int.MaxValue);

        estimates.Add(new CommissionCandidateEstimate
        {
            Year = candidate.Year,
            Month = candidate.Month,
            CityCode = candidate.CityCode,
            Period = period,
            StationCount = stationIds.Count,
            ExistingCashRows = existingCashRows,
            ExistingVasRows = existingVasRows,
            ExistingOleRows = existingOleRows,
            ExistingOleProcessRows = existingOleProcessRows
        });
    }

    Console.WriteLine("Cash candidates ordered by existing stage footprint:");
    foreach (CommissionCandidateEstimate estimate in estimates
        .OrderBy(static item => item.StationCount)
        .ThenBy(static item => item.ExistingCashRows + item.ExistingVasRows)
        .ThenBy(static item => item.CityCode)
        .Take(8))
    {
        Console.WriteLine(
            $"City: {estimate.CityCode} | Period: {estimate.Period} | Stations: {estimate.StationCount} | Existing Cash Rows: {estimate.ExistingCashRows} | Existing VAS Rows: {estimate.ExistingVasRows}");
    }

    Console.WriteLine();
    Console.WriteLine("OverLand candidates ordered by existing stage footprint:");
    foreach (CommissionCandidateEstimate estimate in estimates
        .OrderBy(static item => item.StationCount)
        .ThenBy(static item => item.ExistingOleRows + item.ExistingOleProcessRows)
        .ThenBy(static item => item.CityCode)
        .Take(8))
    {
        Console.WriteLine(
            $"City: {estimate.CityCode} | Period: {estimate.Period} | Stations: {estimate.StationCount} | Existing OLE Rows: {estimate.ExistingOleRows} | Existing OLE Process Rows: {estimate.ExistingOleProcessRows}");
    }

    Console.WriteLine();
}


static async Task<bool> HasCodReturnShipmentDeleteIndexAsync(MySqlConnection connection)
{
    List<TableIndexColumn> indexColumns = (await connection.QueryAsync<TableIndexColumn>(
        @"SELECT
              INDEX_NAME AS IndexName,
              COLUMN_NAME AS ColumnName,
              SEQ_IN_INDEX AS SeqInIndex
          FROM INFORMATION_SCHEMA.STATISTICS
          WHERE TABLE_SCHEMA = 'lcs_hr'
            AND TABLE_NAME = 'cod_returnshipments';")).ToList();

    return indexColumns
        .GroupBy(item => item.IndexName, StringComparer.OrdinalIgnoreCase)
        .Any(group =>
        {
            HashSet<string> columns = group
                .Select(item => item.ColumnName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return columns.Contains("Year")
                && columns.Contains("Month")
                && columns.Contains("Arvl_Dest");
        });
}

static async Task<CodCommissionAuditTrailSummary> LoadCodCommissionAuditTrailSummaryAsync(
    MySqlConnection connection,
    int year,
    int month,
    string cityCode)
{
    return await connection.QuerySingleAsync<CodCommissionAuditTrailSummary>(
        @"SELECT
              SUM(CASE WHEN entrytype = 'Updated' THEN 1 ELSE 0 END) AS UpdatedEntries,
              MIN(CASE WHEN entrytype = 'Inserted' THEN updated_dates END) AS InsertedAt,
              MAX(CASE WHEN entrytype = 'Updated' THEN updated_dates END) AS LatestUpdatedAt
          FROM lcs_hr.audit_trail_hr_codcommission
          WHERE year = @Year
            AND month = @Month
            AND City = @CityCode;",
        new
        {
            Year = year,
            Month = month,
            CityCode = cityCode
        });
}

static async Task<List<int>> GetLocationIdsByStationsAsync(
    MySqlConnection connection,
    IReadOnlyCollection<string> stationIds)
{
    return (await connection.QueryAsync<int>(
        @"SELECT DISTINCT GlLocationId
          FROM lcs_hr.hr_locationmapping
          WHERE BStationId IN @Stations;",
        new { Stations = stationIds.ToArray() }))
        .ToList();
}

static async Task<List<CommissionPreviewCandidate>> LoadHistoricalCashAuditCandidatesAsync(
    MySqlConnection connection,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    if (int.TryParse(yearOverride, out int forcedYear)
        && int.TryParse(monthOverride, out int forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride))
    {
        return new List<CommissionPreviewCandidate>
        {
            new()
            {
                Year = forcedYear,
                Month = forcedMonth,
                CityCode = cityOverride.Trim()
            }
        };
    }

    return (await connection.QueryAsync<CommissionPreviewCandidate>(
        @"SELECT c.Code AS CityCode,
                 CASE WHEN DAY(hc.billing_date) >= 21 THEN YEAR(DATE_ADD(hc.billing_date, INTERVAL 1 MONTH)) ELSE YEAR(hc.billing_date) END AS Year,
                 CASE WHEN DAY(hc.billing_date) >= 21 THEN MONTH(DATE_ADD(hc.billing_date, INTERVAL 1 MONTH)) ELSE MONTH(hc.billing_date) END AS Month
          FROM lcs_hr.hr_cash_consignments hc
          INNER JOIN lcs_hr.hr_locationmapping lm ON hc.Station_id = lm.BStationId
          INNER JOIN lcs_setup.locations l ON lm.GlLocationId = l.LocationID
          INNER JOIN lcs_hr.hr_city c ON l.BILLINGCITYID = c.station_id
          GROUP BY c.Code,
                   CASE WHEN DAY(hc.billing_date) >= 21 THEN YEAR(DATE_ADD(hc.billing_date, INTERVAL 1 MONTH)) ELSE YEAR(hc.billing_date) END,
                   CASE WHEN DAY(hc.billing_date) >= 21 THEN MONTH(DATE_ADD(hc.billing_date, INTERVAL 1 MONTH)) ELSE MONTH(hc.billing_date) END
          HAVING COUNT(*) > 0
          ORDER BY Year DESC, Month DESC, COUNT(*) ASC
          LIMIT 10;",
        commandTimeout: int.MaxValue)).ToList();
}

static async Task<List<CommissionPreviewCandidate>> LoadHistoricalOverLandAuditCandidatesAsync(
    MySqlConnection connection,
    string? yearOverride,
    string? monthOverride,
    string? cityOverride)
{
    if (int.TryParse(yearOverride, out int forcedYear)
        && int.TryParse(monthOverride, out int forcedMonth)
        && !string.IsNullOrWhiteSpace(cityOverride))
    {
        return new List<CommissionPreviewCandidate>
        {
            new()
            {
                Year = forcedYear,
                Month = forcedMonth,
                CityCode = cityOverride.Trim()
            }
        };
    }

    return (await connection.QueryAsync<CommissionPreviewCandidate>(
        @"SELECT c.Code AS CityCode,
                 op.Year AS Year,
                 op.Month AS Month
          FROM lcs_hr.hr_olecommissionprocess op
          INNER JOIN lcs_setup.locations l ON op.GlLocationId = l.LocationID
          INNER JOIN lcs_hr.hr_city c ON l.BILLINGCITYID = c.station_id
          GROUP BY c.Code, op.Year, op.Month
          HAVING COUNT(*) > 0
             AND EXISTS (
                 SELECT 1
                 FROM lcs_hr.hr_olecommission oc
                 INNER JOIN lcs_hr.hr_locationmapping lm ON oc.StationId = lm.BStationId
                 INNER JOIN lcs_setup.locations l2 ON lm.GlLocationId = l2.LocationID
                 WHERE oc.ComYear = op.Year
                   AND oc.ComMonth = op.Month
                   AND l2.BILLINGCITYID = c.station_id
             )
          ORDER BY Year DESC, Month DESC, COUNT(*) ASC
          LIMIT 10;",
        commandTimeout: int.MaxValue)).ToList();
}

static async Task<DateTime> ResolveReturnCodAuditReferenceDateAsync(
    MySqlConnection connection,
    int year,
    int month,
    IReadOnlyCollection<int> locationIds,
    IReadOnlyCollection<string> courierIds)
{
    DateTime? persistedReferenceDate = await connection.ExecuteScalarAsync<DateTime?>(
        @"SELECT MIN(CreatedDate)
          FROM lcs_hr.hr_codreturncommissionprocess
          WHERE Year = @Year
            AND Month = @Month
            AND GlLocationId IN @LocationIds
            AND CourierID IN @CourierIds
            AND RateId IN (100,101,102,103);",
        new
        {
            Year = year,
            Month = month,
            LocationIds = locationIds.ToArray(),
            CourierIds = courierIds.ToArray()
        });

    if (persistedReferenceDate.HasValue)
    {
        return persistedReferenceDate.Value;
    }

    int lastDay = DateTime.DaysInMonth(year, month);
    return new DateTime(year, month, lastDay, 23, 59, 59);
}

static async Task<List<ReturnCodCommissionAuditRow>> LoadExpectedReturnCodCommissionAuditRowsAsync(
    MySqlConnection connection,
    int year,
    int month,
    IReadOnlyCollection<string> stationIds)
{
    return (await connection.QueryAsync<ReturnCodCommissionAuditRow>(
        @"SELECT
              Station_id AS StationId,
              COURIER_ID AS CourierId,
              RateID AS RateId,
              COUNT(*) AS NoOfShipment,
              COUNT(*) AS NoOfPieces,
              CAST(0 AS DECIMAL(12,2)) AS TotalCommission
          FROM lcs_hr.hr_codreturn_consignments
          WHERE Year = @Year
            AND Month = @Month
            AND Station_id IN @Stations
            AND IFNULL(CN_NUMBER, '') <> ''
          GROUP BY Station_id, COURIER_ID, RateID
          ORDER BY Station_id, COURIER_ID, RateID;",
        new
        {
            Year = year,
            Month = month,
            Stations = stationIds.ToArray()
        })).ToList();
}

static async Task<List<ReturnCodProcessAuditRow>> LoadExpectedReturnCodProcessAuditRowsAsync(
    MySqlConnection connection,
    int year,
    int month,
    string cityCode,
    DateTime referenceDate)
{
    return (await connection.QueryAsync<ReturnCodProcessAuditRow>(
        @"SELECT
              el.LocationId AS GlLocationId,
              a.CourierId,
              a.RateID AS RateId,
              CAST(SUM(a.No_Of_Shipment) * p.Rate AS DECIMAL(10,2)) AS TotalAmt
          FROM lcs_hr.hr_codreturncommission a
          INNER JOIN lcs_hr.hr_locationmapping lm ON a.StationId = lm.BStationId
          INNER JOIN lcs_hr.hr_employeeroutecode r
              ON r.LocationId = lm.GlLocationId
             AND a.CourierId = r.RouteCode
             AND (r.FromDate IS NULL OR r.FromDate <= @ReferenceDate)
             AND (r.ToDate IS NULL OR r.ToDate > @ReferenceDate)
          INNER JOIN lcs_hr.hr_employeepersonaldetail e ON r.Emp_No = e.EMP_NO
          INNER JOIN lcs_hr.hr_employeelocationdetails el
              ON e.EMP_NO = el.Emp_No
             AND (el.FromDate IS NULL OR el.FromDate <= @ReferenceDate)
             AND (el.ToDate IS NULL OR el.ToDate > @ReferenceDate)
          INNER JOIN lcs_hr.hr_commissionpolicy p ON p.RateID = a.RateID
          WHERE a.ComMonth = @Month
            AND a.ComYear = @Year
            AND IFNULL(r.CodeType, 0) NOT IN (10,11)
            AND r.citycode = @CityCode
            AND a.RateID IN (100,101,102,103)
          GROUP BY a.StationId, a.CourierId, a.RateID
          ORDER BY el.LocationId, a.CourierId, a.RateID;",
        new
        {
            Year = year,
            Month = month,
            CityCode = cityCode,
            ReferenceDate = referenceDate
        })).ToList();
}

static Dictionary<string, int> BuildMultiplicityMap<T>(
    IEnumerable<T> rows,
    Func<T, string> keySelector)
{
    var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

    foreach (T row in rows)
    {
        string key = keySelector(row);
        if (result.TryGetValue(key, out int currentCount))
        {
            result[key] = currentCount + 1;
        }
        else
        {
            result[key] = 1;
        }
    }

    return result;
}

static List<string> GetMultiplicityMismatchSamples(
    IReadOnlyDictionary<string, int> expected,
    IReadOnlyDictionary<string, int> actual,
    Func<string, string> describeKey)
{
    var mismatches = new List<string>();

    foreach (string key in expected.Keys.Union(actual.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(static key => key))
    {
        expected.TryGetValue(key, out int expectedCount);
        actual.TryGetValue(key, out int actualCount);

        if (expectedCount == actualCount)
        {
            continue;
        }

        mismatches.Add($"{describeKey(key)} | expected rows={expectedCount}, actual rows={actualCount}");
        if (mismatches.Count == 3)
        {
            break;
        }
    }

    return mismatches;
}

static string FormatReturnCodCommissionAuditKey(string key)
{
    string[] parts = key.Split('|');
    return $"Station {parts[0]}, Courier {parts[1]}, Rate {parts[2]}, Shipments {parts[3]}, Pieces {parts[4]}, Total {parts[5]}";
}

static string FormatReturnCodProcessAuditKey(string key)
{
    string[] parts = key.Split('|');
    return $"Location {parts[0]}, Courier {parts[1]}, Rate {parts[2]}, Total {parts[3]}";
}

static (DateTime fromDate, DateTime toDate) ResolveCodCommissionWindow(int year, int month)
{
    DateTime toDate = new(year, month, 20);
    DateTime fromDate = new(year, month, 21);
    return (fromDate.AddMonths(-1), toDate);
}

static async Task<int> GetExpectedCodBackfillCountAsync(
    MySqlConnection operationsConnection,
    IReadOnlyCollection<string> stationIds,
    DateTime fromDate,
    DateTime toDate)
{
    return await operationsConnection.ExecuteScalarAsync<int>(
        @"
SELECT COUNT(*)
FROM (
    SELECT src.CN_NUMBER
    FROM (
        SELECT
            a.CN_NUMBER,
            cr.entry_date AS cr_entry_date
        FROM lcs_db.arival a
        INNER JOIN lcs_db.cod_ranges b ON a.SHART_CN BETWEEN b.start_range AND b.end_range
        LEFT JOIN cod_payment_receive.cod_receive cr ON a.CN_NUMBER = cr.cn_number
        INNER JOIN (
            SELECT
                a.CN_NUMBER,
                MAX(CONCAT(a.COUR_DATE, ' ', a.Cour_Time)) AS maxdate
            FROM lcs_db.arival a
            INNER JOIN lcs_db.cod_ranges b ON a.SHART_CN BETWEEN b.start_range AND b.end_range
            LEFT JOIN cod_payment_receive.cod_receive cr ON a.CN_NUMBER = cr.cn_number
            WHERE a.ARVL_DEST IN @Stations
              AND a.COUR_DATE BETWEEN @FromDate AND @ToDate
              AND a.STATUS IN ('DV')
            GROUP BY a.CN_NUMBER
        ) latest
            ON latest.CN_NUMBER = a.CN_NUMBER
           AND CONCAT(a.COUR_DATE, ' ', a.Cour_Time) = latest.maxdate
        WHERE a.ARVL_DEST IN @Stations
          AND a.COUR_DATE BETWEEN @FromDate AND @ToDate
          AND a.STATUS IN ('DV')
        GROUP BY a.CN_NUMBER
    ) src
    INNER JOIN cod_payment_receive.ecom_bank_transaction_detail_01_31 dep
        ON dep.cn_short = SUBSTRING(src.CN_NUMBER, 3)
    WHERE src.cr_entry_date IS NULL
) matched_backfill;",
        new
        {
            Stations = stationIds.ToArray(),
            FromDate = fromDate.ToString("yyyy-MM-dd"),
            ToDate = toDate.ToString("yyyy-MM-dd")
        },
        commandTimeout: int.MaxValue);
}

static async Task<int> GetHistoricalCodBackfillCountAsync(
    MySqlConnection connection,
    int year,
    int month,
    IReadOnlyCollection<string> stationIds)
{
    return await connection.ExecuteScalarAsync<int>(
        @"SELECT COUNT(*)
          FROM lcs_hr.hr_cod_consignments
          WHERE Cyear = @Year
            AND CMonth = @Month
            AND Arivl_Dest IN @Stations
            AND Cr_Entry_Date IS NOT NULL
            AND cr_mode = 'B';",
        new
        {
            Year = year,
            Month = month,
            Stations = stationIds.ToArray()
        });
}

static async Task<CodCommissionStateSnapshot> LoadCodCommissionStateSnapshotAsync(
    MySqlConnection connection,
    int year,
    int month,
    string cityCode,
    IReadOnlyCollection<string> stationIds)
{
    return await connection.QuerySingleAsync<CodCommissionStateSnapshot>(
        @"SELECT
              (
                  SELECT COUNT(*)
                  FROM lcs_hr.hr_codcommission
                  WHERE Year = @Year
                    AND Month = @Month
                    AND City = @CityCode
              ) AS CommissionRows,
              (
                  SELECT COUNT(*)
                  FROM lcs_hr.hr_cod_consignments
                  WHERE Cyear = @Year
                    AND CMonth = @Month
                    AND Arivl_Dest IN @Stations
              ) AS ConsignmentRows,
              (
                  SELECT COUNT(*)
                  FROM lcs_hr.cod_returnshipments
                  WHERE Year = @Year
                    AND Month = @Month
                    AND Arvl_Dest IN @Stations
              ) AS ReturnShipmentRows;",
        new
        {
            Year = year,
            Month = month,
            CityCode = cityCode,
            Stations = stationIds.ToArray()
        });
}

static async Task<List<string>> GetCodCommissionStationIdsAsync(MySqlConnection connection, string cityCode)
{
    return (await connection.QueryAsync<string>(
        @"SELECT DISTINCT lm.BStationId
          FROM lcs_hr.hr_locationmapping lm
          WHERE lm.GlLocationId IN (
              SELECT l.LocationID
              FROM lcs_setup.locations l
              WHERE l.BILLINGCITYID = (
                  SELECT c.station_id
                  FROM lcs_hr.hr_city c
                  WHERE c.Code = @CityCode
              )
          )
            AND lm.BStationId IS NOT NULL;",
        new { CityCode = cityCode }))
        .ToList();
}

static async Task<List<CodCommissionAuditRow>> LoadExpectedCodCommissionAuditRowsAsync(
    MySqlConnection connection,
    int year,
    int month,
    string cityCode,
    IReadOnlyCollection<string> stationIds)
{
    DateTime toDate = new(year, month, 20);
    DateTime fromDate = new(year, month, 21);
    fromDate = fromDate.AddMonths(-1);

    const string query = @"
WITH xb (Cn_Number, Arivl_Dest, Cour_id, Diff) AS
(
    SELECT
        c.Cn_Number,
        c.Arivl_Dest,
        c.Cour_id,
        CASE
            WHEN c.DateDif > 1 THEN
                IF(
                    (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)) > 0,
                    c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)),
                    IF(
                        (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)) > 0,
                        c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)),
                        IF(
                            (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)) > 0,
                            c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)),
                            IF(
                                (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)) > 0
                                AND c.cr_mode = 'B',
                                c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)),
                                c.DateDif
                            )
                        )
                    )
                )
            ELSE c.DateDif
        END AS Diff
    FROM hr_cod_consignments c
    WHERE c.Cyear = @Year
      AND c.CMonth = @Month
      AND c.Arivl_Dest IN @Stations
      AND (c.Cr_Entry_Date IS NOT NULL OR c.isprepaid = 1)
      AND c.Remarks IS NULL
),
Dvtab(dvcount, cour_id) AS
(
    SELECT COUNT(cd.CN_Number) dvcount, cd.Cour_id
    FROM hr_cod_consignments cd
    WHERE cd.Arivl_Dest IN @Stations
      AND cd.COUR_DATE BETWEEN @FromDate AND @ToDate
      AND cd.Remarks IS NULL
      AND cd.CN_STATUS = 'DV'
    GROUP BY cd.Cour_id
),
TotalTab(tcount, cour_id, RT_Packet) AS
(
    SELECT (cd.AC + cd.PN + cd.RN + cd.NR + cd.IT + cd.DW + cd.DR + cd.DS + cd.DV) tcount,
           cd.CourierID AS Cour_id,
           cd.RT_Packet
    FROM cod_returnshipments cd
    WHERE cd.Arvl_Dest IN @Stations
      AND cd.Month = MONTH(@ToDate)
      AND cd.year = YEAR(@ToDate)
    GROUP BY cd.CourierID
)
SELECT
    InnerTbl.Cour_id AS CourierId,
    InnerTbl.CnCount,
    InnerTbl.CODAmt AS CodAmount,
    CASE
        WHEN (SELECT ((SELECT dvcount FROM Dvtab cd WHERE cd.COUR_ID = InnerTbl.Cour_id) / (SELECT (tcount - RT_Packet) FROM TotalTab cd WHERE cd.COUR_ID = InnerTbl.Cour_id)) * 100) >= (IF((@HrCity = '001' OR @HrCity = '002' OR @HrCity = '003' OR @HrCity = '080'), 85, 80))
            THEN (CODAmt / 100) * 0
        ELSE 0
    END AS Bonus,
    CASE
        WHEN (SELECT ((SELECT dvcount FROM Dvtab cd WHERE cd.COUR_ID = InnerTbl.Cour_id) / (SELECT (tcount - RT_Packet) FROM TotalTab cd WHERE cd.COUR_ID = InnerTbl.Cour_id)) * 100) < (IF((@HrCity = '001' OR @HrCity = '002' OR @HrCity = '003' OR @HrCity = '080'), 85, 80))
            THEN (CODAmt / 100) * 0
        ELSE 0
    END AS Deduction
FROM
(
    SELECT xb.Cour_id,
           COUNT(xb.CN_Number) AS CnCount,
           CASE
               WHEN COUNT(xb.CN_Number) <= 500 THEN COUNT(xb.CN_Number) * 10
               WHEN COUNT(xb.CN_Number) > 500 AND COUNT(xb.CN_Number) <= 750 THEN COUNT(xb.CN_Number) * 15
               WHEN COUNT(xb.CN_Number) > 750 THEN COUNT(xb.CN_Number) * 20
               ELSE 0
           END AS CODAmt
    FROM xb
    WHERE xb.Diff <= 1
    GROUP BY xb.Cour_id
) innerTbl
ORDER BY InnerTbl.Cour_id;";

    List<CodCommissionAuditRow> rows = (await connection.QueryAsync<CodCommissionAuditRow>(
        query,
        new
        {
            ToDate = toDate,
            FromDate = fromDate,
            Year = year,
            Month = month,
            Stations = stationIds.ToArray(),
            HrCity = cityCode
        })).ToList();

    await ApplyExpectedCodCommissionKpiAsync(connection, rows, year, month, cityCode, stationIds);

    return rows;
}

static async Task ApplyExpectedCodCommissionKpiAsync(
    MySqlConnection connection,
    List<CodCommissionAuditRow> rows,
    int year,
    int month,
    string cityCode,
    IReadOnlyCollection<string> stationIds)
{
    if (rows.Count == 0 || stationIds.Count == 0)
    {
        return;
    }

    int[] normalizedStationIds = NormalizeCodCommissionStationIds(stationIds);
    if (normalizedStationIds.Length == 0)
    {
        return;
    }

    var baseScoreSource = await ResolveCodCommissionKpiScoreSourceAsync(connection, year, month, cityCode, normalizedStationIds, CodCommissionKpiSourceSelection.Base);
    if (baseScoreSource != null)
    {
        string baseScoreTableName = EscapeMySqlIdentifier(baseScoreSource.TableName);
        string baseQuery = $@"
WITH xb (Cn_Number, Arivl_Dest, Cour_id, Diff) AS
(
    SELECT
        c.Cn_Number,
        c.Arivl_Dest,
        c.Cour_id,
        CASE
            WHEN c.DateDif > 1 THEN
                IF(
                    (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)) > 0,
                    c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)),
                    IF(
                        (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)) > 0,
                        c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)),
                        IF(
                            (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)) > 0,
                            c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)),
                            IF(
                                (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)) > 0
                                AND c.cr_mode = 'B',
                                c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)),
                                c.DateDif
                            )
                        )
                    )
                )
            ELSE c.DateDif
        END AS Diff
    FROM hr_cod_consignments c
    WHERE c.Cyear = @Year
      AND c.CMonth = @Month
      AND c.Arivl_Dest IN @Stations
      AND (c.Cr_Entry_Date IS NOT NULL OR c.isprepaid = 1)
      AND c.Remarks IS NULL
),
StationCounts(Arivl_Dest, Cour_id, CnCount) AS
(
    SELECT
        xb.Arivl_Dest,
        xb.Cour_id,
        COUNT(xb.CN_Number) AS CnCount
    FROM xb
    WHERE xb.Diff <= 1
    GROUP BY xb.Arivl_Dest, xb.Cour_id
)
SELECT
    LPAD(CAST(counts.Cour_id AS CHAR), 5, '0') AS CourierId,
    ROUND(SUM(CASE WHEN CAST(source.Overall_Score AS DECIMAL(10, 2)) > 0 THEN counts.CnCount * CAST(source.Overall_Score AS DECIMAL(10, 2)) ELSE 0 END), 2) AS Bonus,
    ROUND(SUM(CASE WHEN CAST(source.Overall_Score AS DECIMAL(10, 2)) < 0 THEN counts.CnCount * ABS(CAST(source.Overall_Score AS DECIMAL(10, 2))) ELSE 0 END), 2) AS Deduction
FROM StationCounts counts
INNER JOIN lcs_hr.`{baseScoreTableName}` source
    ON CAST(source.arvl_dest AS UNSIGNED) = CAST(counts.Arivl_Dest AS UNSIGNED)
   AND LPAD(CAST(source.courier_id AS CHAR), 5, '0') = LPAD(CAST(counts.Cour_id AS CHAR), 5, '0')
WHERE CAST(source.arvl_dest AS UNSIGNED) IN @NormalizedStations
  AND source.Overall_Score IS NOT NULL
  AND TRIM(LOWER(COALESCE(source.is_eligible, ''))) = 'eligible'
GROUP BY LPAD(CAST(counts.Cour_id AS CHAR), 5, '0');";

        var baseRows = (await connection.QueryAsync<CodCommissionKpiAuditRow>(
            baseQuery,
            new
            {
                Year = year,
                Month = month,
                Stations = stationIds.ToArray(),
                NormalizedStations = normalizedStationIds
            })).ToDictionary(row => row.CourierId, StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (baseRows.TryGetValue(row.CourierId, out var baseRow))
            {
                row.Bonus = baseRow.Bonus;
                row.Deduction = baseRow.Deduction;
            }
            else
            {
                row.Bonus = 0;
                row.Deduction = 0;
            }
        }
    }

    var bonusRefreshSource = await ResolveCodCommissionKpiScoreSourceAsync(connection, year, month, cityCode, normalizedStationIds, CodCommissionKpiSourceSelection.BonusRefresh);
    if (bonusRefreshSource == null)
    {
        return;
    }

    string bonusScoreTableName = EscapeMySqlIdentifier(bonusRefreshSource.TableName);
    string bonusQuery = $@"
WITH xb (Cn_Number, Arivl_Dest, Cour_id, Diff) AS
(
    SELECT
        c.Cn_Number,
        c.Arivl_Dest,
        c.Cour_id,
        CASE
            WHEN c.DateDif > 1 THEN
                IF(
                    (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)) > 0,
                    c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)),
                    IF(
                        (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)) > 0,
                        c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)),
                        IF(
                            (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)) > 0,
                            c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)),
                            IF(
                                (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)) > 0
                                AND c.cr_mode = 'B',
                                c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)),
                                c.DateDif
                            )
                        )
                    )
                )
            ELSE c.DateDif
        END AS Diff
    FROM hr_cod_consignments c
    WHERE c.Cyear = @Year
      AND c.CMonth = @Month
      AND c.Arivl_Dest IN @Stations
      AND (c.Cr_Entry_Date IS NOT NULL OR c.isprepaid = 1)
      AND c.Remarks IS NULL
),
StationCounts(Arivl_Dest, Cour_id, CnCount) AS
(
    SELECT
        xb.Arivl_Dest,
        xb.Cour_id,
        COUNT(xb.CN_Number) AS CnCount
    FROM xb
    WHERE xb.Diff <= 1
    GROUP BY xb.Arivl_Dest, xb.Cour_id
)
SELECT
    LPAD(CAST(counts.Cour_id AS CHAR), 5, '0') AS CourierId,
    ROUND(SUM(counts.CnCount * CAST(source.Overall_Score AS DECIMAL(10, 2))), 2) AS Bonus,
    0 AS Deduction
FROM StationCounts counts
INNER JOIN lcs_hr.`{bonusScoreTableName}` source
    ON CAST(source.arvl_dest AS UNSIGNED) = CAST(counts.Arivl_Dest AS UNSIGNED)
   AND LPAD(CAST(source.courier_id AS CHAR), 5, '0') = LPAD(CAST(counts.Cour_id AS CHAR), 5, '0')
WHERE CAST(source.arvl_dest AS UNSIGNED) IN @NormalizedStations
  AND source.Overall_Score IS NOT NULL
  AND CAST(source.Overall_Score AS DECIMAL(10, 2)) > 0
  AND TRIM(LOWER(COALESCE(source.is_eligible, ''))) = 'eligible'
GROUP BY LPAD(CAST(counts.Cour_id AS CHAR), 5, '0');";

    var bonusRows = (await connection.QueryAsync<CodCommissionKpiAuditRow>(
        bonusQuery,
        new
        {
            Year = year,
            Month = month,
            Stations = stationIds.ToArray(),
            NormalizedStations = normalizedStationIds
        })).ToDictionary(row => row.CourierId, StringComparer.OrdinalIgnoreCase);

    foreach (var row in rows)
    {
        if (bonusRows.TryGetValue(row.CourierId, out var bonusRow))
        {
            row.Bonus = bonusRow.Bonus;
        }
    }
}

static async Task<CodCommissionKpiScoreSource?> ResolveCodCommissionKpiScoreSourceAsync(
    MySqlConnection connection,
    int year,
    int month,
    string cityCode,
    IReadOnlyCollection<int> normalizedStationIds,
    CodCommissionKpiSourceSelection selection)
{
    var candidates = (await connection.QueryAsync<CodCommissionKpiScoreSource>(
        @"SELECT
              table_name AS TableName,
              create_time AS CreateTime
          FROM information_schema.tables
          WHERE table_schema = 'lcs_hr'
            AND table_name LIKE 'first_attempt_incentivce_validate%'
          ORDER BY create_time DESC, table_name DESC;")).ToList();

    CodCommissionKpiScoreSource? bestSource = null;

    foreach (var candidate in candidates)
    {
        string scoreTableName = EscapeMySqlIdentifier(candidate.TableName);
        string metricsQuery = $@"
WITH xb (Cn_Number, Arivl_Dest, Cour_id, Diff) AS
(
    SELECT
        c.Cn_Number,
        c.Arivl_Dest,
        c.Cour_id,
        CASE
            WHEN c.DateDif > 1 THEN
                IF(
                    (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)) > 0,
                    c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 1)),
                    IF(
                        (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)) > 0,
                        c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 0, 2)),
                        IF(
                            (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)) > 0,
                            c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 6, 0)),
                            IF(
                                (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)) > 0
                                AND c.cr_mode = 'B',
                                c.DateDif - (SELECT lcs_hr.count_Holiday(DATE(IF(c.IsPrepaid = 1, c.Cour_date, c.Delivery_date)), DATE_SUB(DATE(IF(c.IsPrepaid = 1, c.Delivery_date, c.Cr_Entry_Date)), INTERVAL 1 DAY), 5, 0)),
                                c.DateDif
                            )
                        )
                    )
                )
            ELSE c.DateDif
        END AS Diff
    FROM hr_cod_consignments c
    WHERE c.Cyear = @Year
      AND c.CMonth = @Month
      AND c.Arivl_Dest IN @Stations
      AND (c.Cr_Entry_Date IS NOT NULL OR c.isprepaid = 1)
      AND c.Remarks IS NULL
),
StationCounts(Arivl_Dest, Cour_id, CnCount) AS
(
    SELECT
        xb.Arivl_Dest,
        xb.Cour_id,
        COUNT(xb.CN_Number) AS CnCount
    FROM xb
    WHERE xb.Diff <= 1
    GROUP BY xb.Arivl_Dest, xb.Cour_id
)
SELECT
    COUNT(DISTINCT LPAD(CAST(counts.Cour_id AS CHAR), 5, '0')) AS MatchedCouriers,
    COUNT(DISTINCT CASE WHEN CAST(source.Overall_Score AS DECIMAL(10, 2)) > 0 THEN LPAD(CAST(counts.Cour_id AS CHAR), 5, '0') END) AS PositiveMatchedCouriers,
    COUNT(DISTINCT CASE WHEN CAST(source.Overall_Score AS DECIMAL(10, 2)) < 0 THEN LPAD(CAST(counts.Cour_id AS CHAR), 5, '0') END) AS NegativeMatchedCouriers,
    COALESCE(ROUND(SUM(CASE WHEN CAST(source.Overall_Score AS DECIMAL(10, 2)) > 0 THEN counts.CnCount * CAST(source.Overall_Score AS DECIMAL(10, 2)) ELSE 0 END), 2), 0) AS BonusTotal,
    COALESCE(ROUND(SUM(CASE WHEN CAST(source.Overall_Score AS DECIMAL(10, 2)) < 0 THEN counts.CnCount * ABS(CAST(source.Overall_Score AS DECIMAL(10, 2))) ELSE 0 END), 2), 0) AS DeductionTotal
FROM StationCounts counts
INNER JOIN lcs_hr.`{scoreTableName}` source
    ON CAST(source.arvl_dest AS UNSIGNED) = CAST(counts.Arivl_Dest AS UNSIGNED)
   AND LPAD(CAST(source.courier_id AS CHAR), 5, '0') = LPAD(CAST(counts.Cour_id AS CHAR), 5, '0')
WHERE CAST(source.arvl_dest AS UNSIGNED) IN @NormalizedStations
  AND source.Overall_Score IS NOT NULL
  AND TRIM(LOWER(COALESCE(source.is_eligible, ''))) = 'eligible';";

        var metrics = await connection.QuerySingleAsync<CodCommissionKpiScoreSource>(
            metricsQuery,
            new
            {
                Year = year,
                Month = month,
                CityCode = cityCode,
                Stations = normalizedStationIds.Select(id => id.ToString("D5", CultureInfo.InvariantCulture)).ToArray(),
                NormalizedStations = normalizedStationIds.ToArray()
            });

        candidate.MatchedCouriers = metrics.MatchedCouriers;
        candidate.PositiveMatchedCouriers = metrics.PositiveMatchedCouriers;
        candidate.NegativeMatchedCouriers = metrics.NegativeMatchedCouriers;
        candidate.BonusTotal = metrics.BonusTotal;
        candidate.DeductionTotal = metrics.DeductionTotal;

        if (bestSource == null ||
            ShouldPreferCodCommissionKpiSource(candidate, bestSource, selection))
        {
            bestSource = candidate;
        }
    }

    return bestSource;
}

static int[] NormalizeCodCommissionStationIds(IEnumerable<string> stationIds)
{
    return stationIds
        .Select(id => int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int stationId) ? stationId : (int?)null)
        .Where(id => id.HasValue)
        .Select(id => id!.Value)
        .Distinct()
        .ToArray();
}

static string EscapeMySqlIdentifier(string identifier)
{
    if (string.IsNullOrWhiteSpace(identifier))
    {
        throw new InvalidOperationException("Invalid SQL identifier.");
    }

    foreach (char character in identifier)
    {
        if (!(char.IsLetterOrDigit(character) || character == '_'))
        {
            throw new InvalidOperationException("Invalid SQL identifier.");
        }
    }

    return identifier;
}

static bool ShouldPreferCodCommissionKpiSource(
    CodCommissionKpiScoreSource candidate,
    CodCommissionKpiScoreSource currentBest,
    CodCommissionKpiSourceSelection selection)
{
    if (selection == CodCommissionKpiSourceSelection.Base)
    {
        return candidate.NegativeMatchedCouriers > currentBest.NegativeMatchedCouriers
            || (candidate.NegativeMatchedCouriers == currentBest.NegativeMatchedCouriers && candidate.DeductionTotal > currentBest.DeductionTotal)
            || (candidate.NegativeMatchedCouriers == currentBest.NegativeMatchedCouriers && candidate.DeductionTotal == currentBest.DeductionTotal && candidate.MatchedCouriers > currentBest.MatchedCouriers)
            || (candidate.NegativeMatchedCouriers == currentBest.NegativeMatchedCouriers && candidate.DeductionTotal == currentBest.DeductionTotal && candidate.MatchedCouriers == currentBest.MatchedCouriers && (candidate.CreateTime ?? DateTime.MaxValue) < (currentBest.CreateTime ?? DateTime.MaxValue));
    }

    return candidate.PositiveMatchedCouriers > currentBest.PositiveMatchedCouriers
        || (candidate.PositiveMatchedCouriers == currentBest.PositiveMatchedCouriers && (candidate.CreateTime ?? DateTime.MinValue) > (currentBest.CreateTime ?? DateTime.MinValue))
        || (candidate.PositiveMatchedCouriers == currentBest.PositiveMatchedCouriers && (candidate.CreateTime ?? DateTime.MinValue) == (currentBest.CreateTime ?? DateTime.MinValue) && candidate.BonusTotal > currentBest.BonusTotal)
        || (candidate.PositiveMatchedCouriers == currentBest.PositiveMatchedCouriers && (candidate.CreateTime ?? DateTime.MinValue) == (currentBest.CreateTime ?? DateTime.MinValue) && candidate.BonusTotal == currentBest.BonusTotal && candidate.MatchedCouriers > currentBest.MatchedCouriers);
}

static async Task RunCommissionProcessPreviewAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId)
{
    var candidates = (await connection.QueryAsync<CommissionPreviewCandidate>(
        @"SELECT
              op.YEAR AS Year,
              op.MONTH AS Month,
              c.Code AS CityCode,
              COUNT(*) AS OleRowCount
          FROM hr_olecommissionprocess op
          INNER JOIN lcs_hr.hr_locationmapping lm ON lm.GlLocationId = op.GlLocationId
          INNER JOIN lcs_setup.locations l ON l.LocationID = lm.GlLocationId
          INNER JOIN lcs_hr.hr_city c ON c.station_id = l.BILLINGCITYID
          INNER JOIN lcs_user_location ul ON ul.city_code = c.Code AND ul.userid = @UserId
          WHERE NOT EXISTS (
              SELECT 1
              FROM hr_commissionprocess cp
              WHERE cp.Year = op.YEAR
                AND cp.Month = op.MONTH
                AND cp.citycode = c.Code
          )
            AND NOT EXISTS (
                SELECT 1
                FROM hr_closeprocesses hc
                WHERE hc.City = c.Code
                  AND hc.Year = op.YEAR
                  AND hc.Month = op.MONTH
            )
            AND EXISTS (
                SELECT 1
                FROM hr_closeprocesses hc
                WHERE hc.City = c.Code
                  AND hc.Year = CASE WHEN op.MONTH = 1 THEN op.YEAR - 1 ELSE op.YEAR END
                  AND hc.Month = CASE WHEN op.MONTH = 1 THEN 12 ELSE op.MONTH - 1 END
            )
          GROUP BY op.YEAR, op.MONTH, c.Code
          HAVING COUNT(*) > 0
          ORDER BY op.YEAR DESC, op.MONTH DESC, COUNT(*) DESC
          LIMIT 5",
        new { UserId = auditUserId })).ToList();

    if (candidates.Count == 0)
    {
        Console.WriteLine("Commission preview skipped because no clean unprocessed city/month candidates were found.");
        Console.WriteLine();
        return;
    }

    Console.WriteLine("Commission rollback preview completed.");
    Console.WriteLine();

    foreach (var candidate in candidates)
    {
        try
        {
            var preview = await payrollService.PreviewCommissionProcessAsync(candidate.Year, candidate.Month, candidate.CityCode, auditUserId);

            Console.WriteLine($"City: {preview.CityCode}");
            Console.WriteLine($"Period: {preview.Year}-{preview.Month:00}");
            Console.WriteLine($"OLE Source Rows: {candidate.OleRowCount}");
            Console.WriteLine($"Route Rows: {preview.EmployeeRouteCount}");
            Console.WriteLine($"Cash Rows Generated: {preview.CashRowsGenerated}");
            Console.WriteLine($"Commission Rows Inserted: {preview.CommissionRowsInserted}");
            Console.WriteLine($"Adjustment Rows Inserted: {preview.AdjustmentRowsInserted}");
            Console.WriteLine($"Acknowledgment Rows Inserted: {preview.AcknowledgmentRowsInserted}");
            Console.WriteLine($"Total Commission Amount: {preview.TotalCommissionAmount}");

            foreach (var employee in preview.Employees.Take(3))
            {
                Console.WriteLine(
                    $"Employee: {employee.EmpNo} | Route={employee.RouteCode ?? "-"} | WD={employee.WorkingDays} | Eligible={(employee.IsEligible ? "Yes" : "No")} | Total={employee.TotalCommission} | Adjustment={employee.AdjustmentAmount}");
            }

            if (preview.Employees.Count > 3)
            {
                Console.WriteLine($"Additional Employees Previewed: {preview.Employees.Count - 3}");
            }

            Console.WriteLine($"Rollback Integrity Preserved: {(preview.RollbackIntegrityPreserved ? "Yes" : "No")}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"City: {candidate.CityCode} | Period: {candidate.Year}-{candidate.Month:00} | FAILED - {ex.Message}");
        }

        Console.WriteLine();
    }
}

static async Task RunSalaryProcessPreviewAsync(
    MySqlConnection connection,
    PayrollService payrollService,
    string auditUserId)
{
    bool isExecutive = string.Equals(
        await connection.ExecuteScalarAsync<string>(
            @"SELECT user_role
              FROM lcs_users
              WHERE userid = @UserId
              LIMIT 1",
            new { UserId = auditUserId }),
        "023",
        StringComparison.Ordinal);

    var candidates = (await connection.QueryAsync<SalaryPreviewCandidate>(
        @"SELECT
              CASE WHEN prev.Month = 12 THEN prev.Year + 1 ELSE prev.Year END AS Year,
              CASE WHEN prev.Month = 12 THEN 1 ELSE prev.Month + 1 END AS Month,
              prev.City AS CityCode,
              sd.SDID AS DepartmentId,
              sd.FullName AS DepartmentName,
              COUNT(DISTINCT p.EMP_NO) AS EmployeeCount
          FROM hr_closeprocesses prev
          INNER JOIN lcs_user_location ul ON ul.city_code = prev.City AND ul.userid = @UserId
          INNER JOIN hr_employeepersonaldetail p
            ON p.P_CITY_CODE = prev.City
           AND p.emp_status = 'A'
           AND p.LEFT_DATE IS NULL
           AND IFNULL(p.generate_salary, 'Y') = 'Y'
           AND IFNULL(p.dual_job_approve, 'Y') <> 'N'
           AND p.IsExecutive = @IsExecutive
          INNER JOIN hr_employeedepartmentdetails ed
            ON ed.Emp_No = p.EMP_NO
           AND ed.ToDate IS NULL
          INNER JOIN hr_subdepartment sd
            ON sd.SDID = ed.DeptCode
           AND sd.IsDeleted = 0
          WHERE NOT EXISTS (
              SELECT 1
              FROM hr_closeprocesses curr
              WHERE curr.City = prev.City
                AND curr.Year = CASE WHEN prev.Month = 12 THEN prev.Year + 1 ELSE prev.Year END
                AND curr.Month = CASE WHEN prev.Month = 12 THEN 1 ELSE prev.Month + 1 END
          )
            AND NOT EXISTS (
                SELECT 1
                FROM hr_deptsalaryprocessstatus status
                WHERE status.cityID = prev.City
                  AND status.Year = CASE WHEN prev.Month = 12 THEN prev.Year + 1 ELSE prev.Year END
                  AND status.Month = CASE WHEN prev.Month = 12 THEN 1 ELSE prev.Month + 1 END
                  AND status.Dept = sd.SDID
                  AND status.IsCommission = 1
                  AND status.IsNonCommission = 1
            )
            AND LAST_DAY(STR_TO_DATE(CONCAT(
                    CASE WHEN prev.Month = 12 THEN prev.Year + 1 ELSE prev.Year END,
                    '-',
                    CASE WHEN prev.Month = 12 THEN 1 ELSE prev.Month + 1 END,
                    '-01'), '%Y-%c-%d')) <= DATE_ADD(CURDATE(), INTERVAL 1 DAY)
            AND LAST_DAY(STR_TO_DATE(CONCAT(
                    CASE WHEN prev.Month = 12 THEN prev.Year + 1 ELSE prev.Year END,
                    '-',
                    CASE WHEN prev.Month = 12 THEN 1 ELSE prev.Month + 1 END,
                    '-01'), '%Y-%c-%d')) BETWEEN ed.fromdate AND IFNULL(ed.todate, '2099-08-28')
          GROUP BY
              CASE WHEN prev.Month = 12 THEN prev.Year + 1 ELSE prev.Year END,
              CASE WHEN prev.Month = 12 THEN 1 ELSE prev.Month + 1 END,
              prev.City,
              sd.SDID,
              sd.FullName
          HAVING COUNT(DISTINCT p.EMP_NO) > 0
          ORDER BY Year DESC, Month DESC, EmployeeCount DESC
          LIMIT 5",
        new
        {
            UserId = auditUserId,
            IsExecutive = isExecutive ? 1 : 0
        })).ToList();

    if (candidates.Count == 0)
    {
        Console.WriteLine("Salary process preview skipped because no open salary-process candidate was found.");
        Console.WriteLine();
        return;
    }

    Console.WriteLine("Salary process rollback preview completed.");
    Console.WriteLine();

    foreach (var candidate in candidates)
    {
        try
        {
            var model = new SalariesProcessViewModel
            {
                Year = candidate.Year,
                Month = candidate.Month,
                CityCode = candidate.CityCode,
                CommissionFilter = 0,
                SelectedSubDepartments = new List<string> { candidate.DepartmentId }
            };

            var preview = await payrollService.PreviewSalaryProcessAsync(model, auditUserId);
            var department = preview.Departments.First();

            Console.WriteLine($"City: {candidate.CityCode}");
            Console.WriteLine($"Period: {candidate.Year}-{candidate.Month:00}");
            Console.WriteLine($"Department: {candidate.DepartmentId} - {candidate.DepartmentName}");
            Console.WriteLine($"Candidate Employee Rows: {department.CandidateRowCount}");
            Console.WriteLine($"Distinct Employees: {department.DistinctEmployeeCount}");
            Console.WriteLine($"Existing Salary Headers/Details/Loan Deductions/Status: {department.ExistingHeaderCount}/{department.ExistingDetailCount}/{department.ExistingLoanDeductionCount}/{department.ExistingDepartmentStatusCount}");
            Console.WriteLine($"Deleted Rows In Preview: H={department.DeletedHeaderRows}, D={department.DeletedDetailRows}, L={department.DeletedLoanDeductionRows}");
            Console.WriteLine($"Prepared Rows In Preview: H={department.PreparedHeaderRows}, D={department.PreparedDetailRows}, CF={department.PreparedCarryForwardPenaltyRows}");
            Console.WriteLine($"Prepared Tax Scope Cash/Non-Cash: {department.PreparedTaxableCashHeaderRows}/{department.PreparedTaxableNonCashHeaderRows}");
            Console.WriteLine($"Persisted Rows In Preview: H={department.PersistedHeaderRows}, D={department.PersistedDetailRows}, CF={department.PersistedCarryForwardPenaltyRows}");
            Console.WriteLine($"Tax / Loan / Ack / Status Effects: T={department.TaxRowsAffected}, L={department.LoanDeductionRowsInserted}, A={department.AcknowledgmentRowsInserted}, S={department.DepartmentStatusRowsAffected}");
            Console.WriteLine($"Legacy Tax Scope Expected/Actual: {department.ExpectedTaxRowsAffected}/{department.TaxRowsAffected} (Month-Wide Cash Rows={department.MonthWideCashHeaderRowsImpacted}, Match={(department.ExpectedTaxRowsAffected == department.TaxRowsAffected ? "Yes" : "No")})");
            Console.WriteLine($"Preview Totals: H={preview.TotalPersistedHeaderRows}, D={preview.TotalPersistedDetailRows}, CF={preview.TotalPersistedCarryForwardPenaltyRows}, L={preview.TotalLoanDeductionRowsInserted}, A={preview.TotalAcknowledgmentRowsInserted}, S={preview.TotalDepartmentStatusRowsAffected}");
            Console.WriteLine($"Rollback Integrity Preserved: {(preview.RollbackIntegrityPreserved ? "Yes" : "No")}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"City: {candidate.CityCode} | Period: {candidate.Year}-{candidate.Month:00} | Department: {candidate.DepartmentId} | FAILED - {ex.Message}");
        }

        Console.WriteLine();
    }
}

static async Task RunFinalSettlementPreviewAsync(MySqlConnection connection, SettlementService settlementService, string auditUserId)
{
    var candidates = (await connection.QueryAsync<FinalSettlementCandidate>(
        @"SELECT
              t.Emp_No AS EmpNo,
              p.NAME AS EmployeeName,
              t.TerminationDate
          FROM hr_employeeterminationdetails t
          INNER JOIN hr_employeepersonaldetail p ON p.EMP_NO = t.Emp_No
          WHERE t.Settlement = 'Y'
            AND DATE(t.TerminationDate) < CURDATE()
            AND NOT EXISTS (
                SELECT 1
                FROM hr_salaryprocessed_hdr h
                WHERE h.Emp_No = t.Emp_No
                  AND h.SalaryYear = YEAR(t.TerminationDate)
                  AND h.SalaryMonth = MONTH(t.TerminationDate)
            )
            AND NOT EXISTS (
                SELECT 1
                FROM hr_salaryprocessed_hdr h
                WHERE h.Emp_No = t.Emp_No
                  AND h.SalaryYear = YEAR(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH))
                  AND h.SalaryMonth = MONTH(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH))
            )
          ORDER BY t.TerminationDate DESC, t.Emp_No DESC
          LIMIT 3")).ToList();

    if (candidates.Count == 0)
    {
        Console.WriteLine("Final settlement preview skipped because no clean settlement candidates were found.");
        Console.WriteLine();
        return;
    }

    Console.WriteLine("Final settlement rollback preview completed.");
    Console.WriteLine();

    foreach (var candidate in candidates)
    {
        var month1Date = candidate.TerminationDate;
        var month2Date = candidate.TerminationDate.AddMonths(1);

        var month1Attendance = await connection.QueryFirstOrDefaultAsync<SettlementAttendanceSeed>(
            @"SELECT
                  Absents,
                  ruleAbsents AS RuleAbsents,
                  adjustmentAbsent AS AdjustmentAbsent,
                  adjustmentRAbsent AS AdjustmentRuleAbsents,
                  Sundays,
                  Holidays
              FROM hr_employeeattendanceprocess
              WHERE emp_no = @EmpNo AND Year = @Year AND Month = @Month
              LIMIT 1",
            new { candidate.EmpNo, Year = month1Date.Year, Month = month1Date.Month });

        var month2Attendance = await connection.QueryFirstOrDefaultAsync<SettlementAttendanceSeed>(
            @"SELECT
                  Absents,
                  ruleAbsents AS RuleAbsents,
                  adjustmentAbsent AS AdjustmentAbsent,
                  adjustmentRAbsent AS AdjustmentRuleAbsents,
                  Sundays,
                  Holidays
              FROM hr_employeeattendanceprocess
              WHERE emp_no = @EmpNo AND Year = @Year AND Month = @Month
              LIMIT 1",
            new { candidate.EmpNo, Year = month2Date.Year, Month = month2Date.Month });

        var previewModel = new FinalSettlementModel
        {
            EmpNo = candidate.EmpNo,
            EmployeeDescription = candidate.EmployeeName,
            Month1 = month1Date.Month,
            Month2 = month2Date.Month,
            WorkingDays1 = DerivePreviewWorkingDays(month1Attendance, month1Date.Year, month1Date.Month),
            WorkingDays2 = DerivePreviewWorkingDays(month2Attendance, month2Date.Year, month2Date.Month),
            ResignDate = candidate.TerminationDate
        };

        try
        {
            var preview = await settlementService.PreviewFinalSettlementAsync(previewModel, auditUserId);
            Console.WriteLine($"Employee: {preview.EmpNo} - {preview.EmployeeName}");
            Console.WriteLine($"Resign Date: {preview.ResignDate:yyyy-MM-dd}");

            foreach (var month in preview.Months)
            {
                Console.WriteLine(
                    $"Period: {month.SalaryYear}-{month.SalaryMonth:00} | Source={month.AttendanceSource} | Input/Worked Days={month.InputWorkingDays}/{month.WorkedDays} | Abs/RAbs={month.AbsentDays}/{month.RuleAbsentDays} | Basic={month.BasicSalary} | Deduction={month.Deductions} | Tax={month.Tax} | Gross={month.GrossPay} | Total Deduction={month.TotalDeduction} | Bank/Cash={month.AmountBank}/{month.AmountCash} | Net={month.NetPay} | Detail Rows={month.DetailRowsGenerated} | Loan Rows={month.LoanDeductionRowsInserted}");
            }

            Console.WriteLine($"Rollback Integrity Preserved: {(preview.RollbackIntegrityPreserved ? "Yes" : "No")}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Employee: {candidate.EmpNo} - FAILED - {ex.Message}");
        }

        Console.WriteLine();
    }
}

static async Task RunFinalSettlementReplayAuditAsync(
    MySqlConnection connection,
    SettlementService settlementService,
    string auditUserId)
{
    var candidates = (await connection.QueryAsync<FinalSettlementReplayCandidate>(
        @"SELECT
              t.Emp_No AS EmpNo,
              p.NAME AS EmployeeName,
              t.TerminationDate,
              COALESCE((
                  SELECT h.WorkedDays
                  FROM hr_salaryprocessed_hdr h
                  WHERE h.Emp_No = t.Emp_No
                    AND h.SalaryYear = YEAR(t.TerminationDate)
                    AND h.SalaryMonth = MONTH(t.TerminationDate)
                  ORDER BY h.SalaryProcessedDate DESC
                  LIMIT 1
              ), 0) AS WorkingDays1,
              COALESCE((
                  SELECT h.WorkedDays
                  FROM hr_salaryprocessed_hdr h
                  WHERE h.Emp_No = t.Emp_No
                    AND h.SalaryYear = YEAR(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH))
                    AND h.SalaryMonth = MONTH(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH))
                  ORDER BY h.SalaryProcessedDate DESC
                  LIMIT 1
              ), 0) AS WorkingDays2
          FROM hr_employeeterminationdetails t
          INNER JOIN hr_employeepersonaldetail p ON p.EMP_NO = t.Emp_No
          WHERE t.Settlement = 'Y'
            AND t.Code = (
                SELECT MAX(t2.Code)
                FROM hr_employeeterminationdetails t2
                WHERE t2.Emp_No = t.Emp_No
            )
            AND EXISTS (
                SELECT 1
                FROM hr_salaryprocessed_hdr h
                WHERE h.Emp_No = t.Emp_No
                  AND h.SalaryYear = YEAR(t.TerminationDate)
                  AND h.SalaryMonth = MONTH(t.TerminationDate)
            )
            AND EXISTS (
                SELECT 1
                FROM hr_salaryprocessed_hdr h
                WHERE h.Emp_No = t.Emp_No
                  AND h.SalaryYear = YEAR(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH))
                  AND h.SalaryMonth = MONTH(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH))
            )
          ORDER BY t.TerminationDate DESC, t.Emp_No DESC
          LIMIT 3")).ToList();

    if (candidates.Count == 0)
    {
        Console.WriteLine("Final settlement replay audit skipped because no two-month historical candidates were found.");
        Console.WriteLine();
        return;
    }

    Console.WriteLine("Final settlement replay audit completed.");
    Console.WriteLine();

    int totalMonthMismatches = 0;

    foreach (var candidate in candidates)
    {
        var replayModel = new FinalSettlementModel
        {
            EmpNo = candidate.EmpNo,
            EmployeeDescription = candidate.EmployeeName,
            Month1 = candidate.TerminationDate.Month,
            Month2 = candidate.TerminationDate.AddMonths(1).Month,
            WorkingDays1 = candidate.WorkingDays1,
            WorkingDays2 = candidate.WorkingDays2,
            ResignDate = candidate.TerminationDate
        };

        var actualMonths = (await connection.QueryAsync<HistoricalSettlementMonthRow>(
            @"SELECT
                  h.SalaryYear,
                  h.SalaryMonth,
                  h.WorkedDays,
                  h.AbsentDays,
                  h.RAbsentDays AS RuleAbsentDays,
                  h.BasicSalary,
                  h.Allowances,
                  h.deductions AS Deductions,
                  h.Loan,
                  h.Advance,
                  h.Tax,
                  h.GrossPay,
                  h.Total_Deduction AS TotalDeduction,
                  h.NetPay,
                  h.amount_bank AS AmountBank,
                  h.amount_cash AS AmountCash,
                  h.Payment_mode AS PaymentMode,
                  (
                      SELECT COUNT(*)
                      FROM hr_salaryprocessed_dtl d
                      WHERE d.Emp_No = h.Emp_No
                        AND d.SalaryYear = h.SalaryYear
                        AND d.SalaryMonth = h.SalaryMonth
                  ) AS DetailRowCount,
                  (
                      SELECT COUNT(*)
                      FROM hr_employeeloandeduction ld
                      WHERE ld.Emp_No = h.Emp_No
                        AND ld.Comments = h.Comments
                  ) AS LoanDeductionCount
              FROM hr_salaryprocessed_hdr h
              WHERE h.Emp_No = @EmpNo
                AND (
                    (h.SalaryYear = YEAR(@TerminationDate) AND h.SalaryMonth = MONTH(@TerminationDate))
                    OR
                    (h.SalaryYear = YEAR(DATE_ADD(@TerminationDate, INTERVAL 1 MONTH)) AND h.SalaryMonth = MONTH(DATE_ADD(@TerminationDate, INTERVAL 1 MONTH)))
                )
              ORDER BY h.SalaryYear, h.SalaryMonth",
            new
            {
                candidate.EmpNo,
                candidate.TerminationDate
            })).ToDictionary(x => (x.SalaryYear, x.SalaryMonth));

        try
        {
            var replay = await settlementService.ReplayFinalSettlementAsync(replayModel, auditUserId);
            Console.WriteLine($"Employee: {replay.EmpNo} - {replay.EmployeeName}");
            Console.WriteLine($"Resign Date: {replay.ResignDate:yyyy-MM-dd}");

            foreach (var month in replay.Months)
            {
                if (!actualMonths.TryGetValue((month.SalaryYear, month.SalaryMonth), out var actual))
                {
                    totalMonthMismatches++;
                    Console.WriteLine($"Period: {month.SalaryYear}-{month.SalaryMonth:00} | Historical row missing.");
                    continue;
                }

                var mismatches = new List<string>();

                CompareSettlementValue(mismatches, "WorkedDays", month.WorkedDays, actual.WorkedDays);
                CompareSettlementValue(mismatches, "AbsentDays", month.AbsentDays, actual.AbsentDays);
                CompareSettlementValue(mismatches, "RuleAbsentDays", month.RuleAbsentDays, actual.RuleAbsentDays);
                CompareSettlementValue(mismatches, "BasicSalary", month.BasicSalary, actual.BasicSalary);
                CompareSettlementValue(mismatches, "Allowances", month.Allowances, actual.Allowances);
                CompareSettlementValue(mismatches, "Deductions", month.Deductions, actual.Deductions);
                CompareSettlementValue(mismatches, "Loan", month.Loan, actual.Loan);
                CompareSettlementValue(mismatches, "Advance", month.Advance, actual.Advance);
                CompareSettlementValue(mismatches, "Tax", month.Tax, actual.Tax);
                CompareSettlementValue(mismatches, "GrossPay", month.GrossPay, actual.GrossPay);
                CompareSettlementValue(mismatches, "TotalDeduction", month.TotalDeduction, actual.TotalDeduction);
                CompareSettlementValue(mismatches, "NetPay", month.NetPay, actual.NetPay);
                CompareSettlementValue(mismatches, "AmountBank", month.AmountBank, actual.AmountBank);
                CompareSettlementValue(mismatches, "AmountCash", month.AmountCash, actual.AmountCash);
                CompareSettlementValue(mismatches, "PaymentMode", month.PaymentMode, actual.PaymentMode);
                CompareSettlementValue(mismatches, "DetailRows", month.DetailRowsGenerated, actual.DetailRowCount);
                CompareSettlementValue(mismatches, "LoanRows", month.LoanDeductionRowsInserted, actual.LoanDeductionCount);

                if (mismatches.Count > 0)
                {
                    totalMonthMismatches++;
                }

                Console.WriteLine(
                    $"Period: {month.SalaryYear}-{month.SalaryMonth:00} | Match={(mismatches.Count == 0 ? "Yes" : "No")} | Worked={month.WorkedDays}/{actual.WorkedDays} | Gross={month.GrossPay}/{actual.GrossPay} | Total Deduction={month.TotalDeduction}/{actual.TotalDeduction} | Net={month.NetPay}/{actual.NetPay} | Loan Rows={month.LoanDeductionRowsInserted}/{actual.LoanDeductionCount} | Detail Rows={month.DetailRowsGenerated}/{actual.DetailRowCount}");

                if (mismatches.Count > 0)
                {
                    Console.WriteLine($"Mismatch Detail: {string.Join("; ", mismatches)}");
                }
            }
        }
        catch (Exception ex)
        {
            totalMonthMismatches++;
            Console.WriteLine($"Employee: {candidate.EmpNo} - FAILED - {ex.Message}");
        }

        Console.WriteLine();
    }

    Console.WriteLine($"Final settlement replay audit mismatched months: {totalMonthMismatches}");
    Console.WriteLine();
}

static async Task RunFinalSettlementHistoryAuditAsync(MySqlConnection connection)
{
    var summary = await connection.QuerySingleAsync<FinalSettlementHistoryAudit>(
        @"SELECT
              COUNT(*) AS TotalRows,
              SUM(
                  CASE
                      WHEN ap.emp_no IS NULL THEN 1
                      ELSE 0
                  END
              ) AS NoAttendanceRows,
              SUM(
                  CASE
                      WHEN ap.emp_no IS NOT NULL
                           AND h.WorkedDays = CASE
                               WHEN (IFNULL(ap.Sundays, 0) + IFNULL(ap.Holidays, 0) + IFNULL(ap.ruleAbsents, 0) + IFNULL(ap.Absents, 0)) >= 30
                                   THEN 0
                               ELSE GREATEST(
                                   0,
                                   (CASE
                                       WHEN h.SalaryMonth = 1
                                           THEN DATEDIFF(DATE(CONCAT(h.SalaryYear, '-01-25')), DATE(CONCAT(h.SalaryYear - 1, '-12-26'))) + 1
                                       ELSE DATEDIFF(DATE(CONCAT(h.SalaryYear, '-', LPAD(h.SalaryMonth, 2, '0'), '-25')), DATE(CONCAT(h.SalaryYear, '-', LPAD(h.SalaryMonth - 1, 2, '0'), '-26'))) + 1
                                   END) - (IFNULL(ap.Absents, 0) + IFNULL(ap.ruleAbsents, 0))
                               )
                           END
                          THEN 1
                      ELSE 0
                  END
              ) AS RawAttendanceFormulaMatches,
              SUM(
                  CASE
                      WHEN ap.emp_no IS NOT NULL
                           AND h.WorkedDays = CASE
                               WHEN (IFNULL(ap.Sundays, 0) + IFNULL(ap.Holidays, 0) + GREATEST(0, IFNULL(ap.ruleAbsents, 0) - IFNULL(ap.adjustmentRAbsent, 0)) + GREATEST(0, IFNULL(ap.Absents, 0) - IFNULL(ap.adjustmentAbsent, 0))) >= 30
                                   THEN 0
                               ELSE GREATEST(
                                   0,
                                   (CASE
                                       WHEN h.SalaryMonth = 1
                                           THEN DATEDIFF(DATE(CONCAT(h.SalaryYear, '-01-25')), DATE(CONCAT(h.SalaryYear - 1, '-12-26'))) + 1
                                       ELSE DATEDIFF(DATE(CONCAT(h.SalaryYear, '-', LPAD(h.SalaryMonth, 2, '0'), '-25')), DATE(CONCAT(h.SalaryYear, '-', LPAD(h.SalaryMonth - 1, 2, '0'), '-26'))) + 1
                                   END) - (GREATEST(0, IFNULL(ap.Absents, 0) - IFNULL(ap.adjustmentAbsent, 0)) + GREATEST(0, IFNULL(ap.ruleAbsents, 0) - IFNULL(ap.adjustmentRAbsent, 0)))
                               )
                           END
                          THEN 1
                      ELSE 0
                  END
              ) AS AdjustedAttendanceFormulaMatches,
              SUM(
                  CASE
                      WHEN h.AbsentDays = GREATEST(0, IFNULL(ap.Absents, 0) - IFNULL(ap.adjustmentAbsent, 0))
                           AND h.RAbsentDays = GREATEST(0, IFNULL(ap.ruleAbsents, 0) - IFNULL(ap.adjustmentRAbsent, 0))
                          THEN 1
                      ELSE 0
                  END
              ) AS AdjustedAbsenceBalanceMatches,
              SUM(
                  CASE
                      WHEN h.WorkedDays > 0
                           AND h.AbsentDays = GREATEST(
                               0,
                               (CASE
                                   WHEN h.SalaryMonth = 1
                                       THEN DATEDIFF(DATE(CONCAT(h.SalaryYear, '-01-25')), DATE(CONCAT(h.SalaryYear - 1, '-12-26'))) + 1
                                   ELSE DATEDIFF(DATE(CONCAT(h.SalaryYear, '-', LPAD(h.SalaryMonth, 2, '0'), '-25')), DATE(CONCAT(h.SalaryYear, '-', LPAD(h.SalaryMonth - 1, 2, '0'), '-26'))) + 1
                               END) - h.WorkedDays - IFNULL(h.RAbsentDays, 0)
                           )
                          THEN 1
                      ELSE 0
                  END
              ) AS ManualWorkingDayBalanceMatches
          FROM hr_employeeterminationdetails t
          INNER JOIN hr_salaryprocessed_hdr h ON h.Emp_No = t.Emp_No
          LEFT JOIN hr_employeeattendanceprocess ap
              ON ap.emp_no = h.Emp_No
             AND ap.Year = h.SalaryYear
             AND ap.Month = h.SalaryMonth
          WHERE t.Settlement = 'Y'
            AND (
                (h.SalaryYear = YEAR(t.TerminationDate) AND h.SalaryMonth = MONTH(t.TerminationDate))
                OR
                (h.SalaryYear = YEAR(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH)) AND h.SalaryMonth = MONTH(DATE_ADD(t.TerminationDate, INTERVAL 1 MONTH)))
            )");

    Console.WriteLine("Final settlement history audit:");
    Console.WriteLine($"Historical rows reviewed: {summary.TotalRows}");
    Console.WriteLine($"Rows without attendance snapshot: {summary.NoAttendanceRows}");
    Console.WriteLine($"Raw attendance formula matches: {summary.RawAttendanceFormulaMatches}");
    Console.WriteLine($"Adjusted attendance formula matches: {summary.AdjustedAttendanceFormulaMatches}");
    Console.WriteLine($"Adjusted absence/rule balance matches: {summary.AdjustedAbsenceBalanceMatches}");
    Console.WriteLine($"Manual worked-day balance matches: {summary.ManualWorkingDayBalanceMatches}");
    Console.WriteLine();
}

static bool ValidateAttendanceAdjustments(DataTable resultSet, out DataTable wrongAdjustments)
{
    wrongAdjustments = resultSet.Clone();
    wrongAdjustments.Rows.Clear();

    foreach (DataRow row in resultSet.Rows)
    {
        int absents = Convert.ToInt32(row["Absents"]);
        int adjustmentAbsent = Convert.ToInt32(row["adjustmentAbsent"]);
        int ruleAbsents = Convert.ToInt32(row["ruleAbsents"]);
        int adjustmentRuleAbsent = Convert.ToInt32(row["adjustmentRAbsent"]);

        if (adjustmentAbsent > absents || adjustmentRuleAbsent > ruleAbsents)
        {
            wrongAdjustments.ImportRow(row);
        }
    }

    return wrongAdjustments.Rows.Count == 0;
}

static (int year, int month) ResolvePayrollCycle(DateTime checkDate)
{
    if (checkDate.Day >= 26)
    {
        return checkDate.Month == 12
            ? (checkDate.Year + 1, 1)
            : (checkDate.Year, checkDate.Month + 1);
    }

    return (checkDate.Year, checkDate.Month);
}

static int DerivePreviewWorkingDays(SettlementAttendanceSeed? attendance, int year, int month)
{
    if (attendance == null)
    {
        return 1;
    }

    int periodDays = month - 1 == 0
        ? (new DateTime(year, month, 25) - new DateTime(year - 1, 12, 26)).Days + 1
        : (new DateTime(year, month, 25) - new DateTime(year, month - 1, 26)).Days + 1;

    int adjustedAbsents = Math.Max(0, attendance.Absents - attendance.AdjustmentAbsent);
    int adjustedRuleAbsents = Math.Max(0, attendance.RuleAbsents - attendance.AdjustmentRuleAbsents);

    if (attendance.Sundays + attendance.Holidays + adjustedAbsents + adjustedRuleAbsents >= 30)
    {
        return 0;
    }

    return Math.Max(0, periodDays - (adjustedAbsents + adjustedRuleAbsents));
}

static void CompareSettlementValue(List<string> mismatches, string label, object? expected, object? actual)
{
    if (expected is string expectedText && actual is string actualText)
    {
        if (!string.Equals(expectedText.Trim(), actualText.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            mismatches.Add($"{label} {expected} <> {actual}");
        }
        return;
    }

    if (!Equals(expected, actual))
    {
        mismatches.Add($"{label} {expected} <> {actual}");
    }
}

static string ResolveMvcProjectDirectory()
{
    var searchRoots = new[]
    {
        new DirectoryInfo(AppContext.BaseDirectory),
        new DirectoryInfo(Directory.GetCurrentDirectory())
    };

    var checkedPaths = new List<string>();

    foreach (var searchRoot in searchRoots)
    {
        for (var current = searchRoot; current != null; current = current.Parent)
        {
            foreach (var candidatePath in new[]
                     {
                         current.FullName,
                         Path.Combine(current.FullName, "LCS_HR_MVC")
                     })
            {
                checkedPaths.Add(candidatePath);

                if (File.Exists(Path.Combine(candidatePath, "appsettings.json")))
                {
                    return candidatePath;
                }
            }
        }
    }

    throw new DirectoryNotFoundException(
        $"Could not locate the MVC project directory. Checked: {string.Join(", ", checkedPaths.Distinct())}");
}

file sealed class PendingIncrementCandidate
{
    public string Code { get; set; } = string.Empty;
    public string EmpNo { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public DateTime? FromDate { get; set; }
    public decimal Amount { get; set; }
}

file sealed class IncrementBaseline
{
    public int IncrementStatusId { get; set; }
    public decimal SalaryAmount { get; set; }
    public int OpenFixedAllowanceCount { get; set; }
}

file sealed class IncrementFormulaSnapshot
{
    public decimal TotalIncrements { get; set; }
    public decimal TotalDecrements { get; set; }
}

file sealed class ReportSample
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string EmpNo { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
}

file sealed class AttendanceSample
{
    public string CityCode { get; set; } = string.Empty;
    public int EmployeeCount { get; set; }
    public DateTime LastCheckDate { get; set; }
}

file sealed class CommissionPreviewCandidate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
    public int OleRowCount { get; set; }
}

file sealed class CommissionCandidateEstimate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
    public string Period { get; set; } = string.Empty;
    public int StationCount { get; set; }
    public int ExistingCashRows { get; set; }
    public int ExistingVasRows { get; set; }
    public int ExistingOleRows { get; set; }
    public int ExistingOleProcessRows { get; set; }
}

file sealed class CodCommissionPreviewCandidate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
}

file sealed class CodCommissionBackfillCandidate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
    public int IsProcessed { get; set; }
}

file sealed class CodCommissionHistoricalCandidate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
    public int ActualRows { get; set; }
}

file sealed class CodCommissionAuditRow
{
    public string CourierId { get; set; } = string.Empty;
    public int CnCount { get; set; }
    public decimal CodAmount { get; set; }
    public decimal Bonus { get; set; }
    public decimal Deduction { get; set; }
}

file sealed class CodCommissionKpiAuditRow
{
    public string CourierId { get; set; } = string.Empty;
    public decimal Bonus { get; set; }
    public decimal Deduction { get; set; }
}

file sealed class CodCommissionKpiScoreSource
{
    public string TableName { get; set; } = string.Empty;
    public DateTime? CreateTime { get; set; }
    public int MatchedCouriers { get; set; }
    public int PositiveMatchedCouriers { get; set; }
    public int NegativeMatchedCouriers { get; set; }
    public decimal BonusTotal { get; set; }
    public decimal DeductionTotal { get; set; }
}

file enum CodCommissionKpiSourceSelection
{
    Base,
    BonusRefresh
}

file sealed class CodCommissionStateSnapshot
{
    public int CommissionRows { get; set; }
    public int ConsignmentRows { get; set; }
    public int ReturnShipmentRows { get; set; }
}

file sealed class CodCommissionAuditTrailSummary
{
    public int UpdatedEntries { get; set; }
    public DateTime? InsertedAt { get; set; }
    public DateTime? LatestUpdatedAt { get; set; }
}

file sealed class ReturnCodCommissionPreviewCandidate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
}

file sealed class ReturnCodCommissionHistoricalCandidate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
    public int ActualRows { get; set; }
}

file sealed class ReturnCodCommissionAuditRow
{
    public string StationId { get; set; } = string.Empty;
    public string CourierId { get; set; } = string.Empty;
    public int RateId { get; set; }
    public int NoOfShipment { get; set; }
    public int NoOfPieces { get; set; }
    public decimal TotalCommission { get; set; }
}

file sealed class ReturnCodProcessAuditRow
{
    public int GlLocationId { get; set; }
    public string CourierId { get; set; } = string.Empty;
    public int RateId { get; set; }
    public decimal TotalAmt { get; set; }
}

file sealed class TableIndexColumn
{
    public string IndexName { get; set; } = string.Empty;
    public string ColumnName { get; set; } = string.Empty;
    public int SeqInIndex { get; set; }
}

file sealed class SalaryPreviewCandidate
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string CityCode { get; set; } = string.Empty;
    public string DepartmentId { get; set; } = string.Empty;
    public string DepartmentName { get; set; } = string.Empty;
    public int EmployeeCount { get; set; }
}

file sealed class FinalSettlementCandidate
{
    public string EmpNo { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public DateTime TerminationDate { get; set; }
}

file sealed class FinalSettlementReplayCandidate
{
    public string EmpNo { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public DateTime TerminationDate { get; set; }
    public int WorkingDays1 { get; set; }
    public int WorkingDays2 { get; set; }
}

file sealed class SettlementAttendanceSeed
{
    public int Absents { get; set; }
    public int RuleAbsents { get; set; }
    public int AdjustmentAbsent { get; set; }
    public int AdjustmentRuleAbsents { get; set; }
    public int Sundays { get; set; }
    public int Holidays { get; set; }
}

file sealed class HistoricalSettlementMonthRow
{
    public int SalaryYear { get; set; }
    public int SalaryMonth { get; set; }
    public int WorkedDays { get; set; }
    public int AbsentDays { get; set; }
    public int RuleAbsentDays { get; set; }
    public decimal BasicSalary { get; set; }
    public decimal Allowances { get; set; }
    public decimal Deductions { get; set; }
    public decimal Loan { get; set; }
    public decimal Advance { get; set; }
    public decimal Tax { get; set; }
    public decimal GrossPay { get; set; }
    public decimal TotalDeduction { get; set; }
    public decimal NetPay { get; set; }
    public decimal AmountBank { get; set; }
    public decimal AmountCash { get; set; }
    public string PaymentMode { get; set; } = string.Empty;
    public int DetailRowCount { get; set; }
    public int LoanDeductionCount { get; set; }
}

file sealed class FinalSettlementHistoryAudit
{
    public int TotalRows { get; set; }
    public int NoAttendanceRows { get; set; }
    public int RawAttendanceFormulaMatches { get; set; }
    public int AdjustedAttendanceFormulaMatches { get; set; }
    public int AdjustedAbsenceBalanceMatches { get; set; }
    public int ManualWorkingDayBalanceMatches { get; set; }
}
