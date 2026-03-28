using Dapper;
using Hangfire;
using LCS_HR_MVC.Data;
using LCS_HR_MVC.Hubs;
using LCS_HR_MVC.Models;
using LCS_HR_MVC.Models.Payroll;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using MySql.Data.MySqlClient;

namespace LCS_HR_MVC.Services
{
    public class CommissionAutomationService : ICommissionAutomationService
    {
        private readonly IDbConnectionFactory _connectionFactory;
        private readonly IPayrollService _payrollService;
        private readonly IHubContext<CommissionProgressHub> _hubContext;
        private readonly ILogger<CommissionAutomationService> _logger;
        private readonly IBackgroundJobClient _backgroundJobClient;
        private readonly IConfiguration _configuration;

        private static readonly string[] CommissionTypes =
        {
            "CashCommission",
            "CodCommission",
            "OverLandCommission",
            "ReturnCodCommission",
            "CommissionProcess"
        };

        // Fallback user ID for the "Automation" system account (userID = 210 in lcs_users)
        private const string AutomationUserId = "210";

        public CommissionAutomationService(
            IDbConnectionFactory connectionFactory,
            IPayrollService payrollService,
            IHubContext<CommissionProgressHub> hubContext,
            ILogger<CommissionAutomationService> logger,
            IBackgroundJobClient backgroundJobClient,
            IConfiguration configuration)
        {
            _connectionFactory = connectionFactory;
            _payrollService = payrollService;
            _hubContext = hubContext;
            _logger = logger;
            _backgroundJobClient = backgroundJobClient;
            _configuration = configuration;
        }

        // Called by the recurring Hangfire job so DateTime.Now is evaluated at fire time
        public Task TriggerScheduledAsync()
        {
            var now = DateTime.Now;
            return StartAutomationAsync(now.Year, now.Month, "Scheduled", AutomationUserId);
        }

        public async Task<string> StartAutomationAsync(int year, int month, string triggeredBy, string userId)
        {
            using var connection = _connectionFactory.CreateConnection() as MySqlConnection
                ?? throw new InvalidOperationException("Cannot create database connection.");
            await connection.OpenAsync();

            var existingEntries = (await connection.QueryAsync<CommissionAutomationLogEntry>(
                @"SELECT id AS Id, job_run_id AS JobRunId, year AS Year, month AS Month,
                         commission_type AS CommissionType, city_code AS CityCode, city_name AS CityName,
                         status AS Status, progress_pct AS ProgressPct, started_at AS StartedAt,
                         completed_at AS CompletedAt, error_message AS ErrorMessage,
                         retry_count AS RetryCount, processed_count AS ProcessedCount,
                         total_count AS TotalCount, created_at AS CreatedAt, updated_at AS UpdatedAt
                  FROM hr_commission_automation_log
                  WHERE year = @Year AND month = @Month
                  ORDER BY id ASC",
                new { Year = year, Month = month })).ToList();

            string jobRunId;

            if (existingEntries.Any())
            {
                var incompleteEntries = existingEntries.Where(e => e.Status != "Completed").ToList();

                if (incompleteEntries.Any())
                {
                    // Resume the existing run
                    jobRunId = existingEntries.First().JobRunId;

                    foreach (var entry in incompleteEntries)
                    {
                        if (entry.RetryCount >= 3)
                            continue; // Permanently failed — leave as-is

                        await connection.ExecuteAsync(
                            @"UPDATE hr_commission_automation_log
                              SET status = 'Pending', retry_count = 0, error_message = NULL,
                                  started_at = NULL, updated_at = NOW()
                              WHERE id = @Id AND status != 'Completed'",
                            new { entry.Id });
                    }
                }
                else
                {
                    // All entries completed — fresh re-run
                    jobRunId = GenerateJobRunId();
                    await InsertAllPendingEntriesAsync(connection, jobRunId, year, month);
                }
            }
            else
            {
                // Brand new run
                jobRunId = GenerateJobRunId();
                await InsertAllPendingEntriesAsync(connection, jobRunId, year, month);
            }

            bool alreadyRunning = existingEntries.Any(e => e.Status == "Running");
            if (alreadyRunning)
            {
                _logger.LogWarning("Commission automation for {Year}/{Month} is already running — skipping duplicate enqueue.", year, month);
                return jobRunId;
            }

            _backgroundJobClient.Enqueue<ICommissionAutomationService>(
                svc => svc.ExecuteAutomationJobAsync(jobRunId, year, month, userId));

            _logger.LogInformation(
                "Commission automation started by {User}: jobRunId={JobRunId}, {Year}/{Month}",
                triggeredBy, jobRunId, year, month);

            return jobRunId;
        }

        private static string GenerateJobRunId() => Guid.NewGuid().ToString("N")[..20];

        private async Task InsertAllPendingEntriesAsync(
            MySqlConnection connection, string jobRunId, int year, int month)
        {
            var cities = (await connection.QueryAsync<(string Code, string FullName)>(
                "SELECT Code, FullName FROM hr_city ORDER BY FullName ASC")).ToList();

            if (!cities.Any())
                throw new InvalidOperationException("No cities found in hr_city table.");

            foreach (var city in cities)
            {
                foreach (var commType in CommissionTypes)
                {
                    await connection.ExecuteAsync(
                        @"INSERT INTO hr_commission_automation_log
                          (job_run_id, year, month, commission_type, city_code, city_name, status, progress_pct, retry_count)
                          VALUES (@JobRunId, @Year, @Month, @CommissionType, @CityCode, @CityName, 'Pending', 0, 0)",
                        new
                        {
                            JobRunId = jobRunId,
                            Year = year,
                            Month = month,
                            CommissionType = commType,
                            CityCode = city.Code,
                            CityName = city.FullName
                        });
                }
            }
        }

        public async Task ExecuteAutomationJobAsync(string jobRunId, int year, int month, string userId)
        {
            _logger.LogInformation(
                "Commission automation job executing: jobRunId={JobRunId}, {Year}/{Month}",
                jobRunId, year, month);

            using var connection = _connectionFactory.CreateConnection() as MySqlConnection
                ?? throw new InvalidOperationException("Cannot create database connection.");
            await connection.OpenAsync();

            var entries = (await connection.QueryAsync<CommissionAutomationLogEntry>(
                @"SELECT id AS Id, job_run_id AS JobRunId, year AS Year, month AS Month,
                         commission_type AS CommissionType, city_code AS CityCode, city_name AS CityName,
                         status AS Status, progress_pct AS ProgressPct, started_at AS StartedAt,
                         completed_at AS CompletedAt, error_message AS ErrorMessage,
                         retry_count AS RetryCount, processed_count AS ProcessedCount,
                         total_count AS TotalCount, created_at AS CreatedAt, updated_at AS UpdatedAt
                  FROM hr_commission_automation_log
                  WHERE job_run_id = @JobRunId
                  ORDER BY id ASC",
                new { JobRunId = jobRunId })).ToList();

            if (!entries.Any())
            {
                _logger.LogWarning("No entries found for jobRunId={JobRunId}. Nothing to process.", jobRunId);
                return;
            }

            var cityGroups = entries
                .Select(e => new { e.CityCode, e.CityName })
                .Distinct()
                .OrderBy(c => c.CityName)
                .ToList();

            await BroadcastLogAsync(jobRunId, "INFO", "", "", "",
                $"Job started — {cityGroups.Count} cities × {CommissionTypes.Length} commission types ({entries.Count} tasks total). Period: {year}/{month:D2}");

            foreach (var city in cityGroups)
            {
                foreach (var commType in CommissionTypes)
                {
                    var entry = entries.FirstOrDefault(
                        e => e.CityCode == city.CityCode && e.CommissionType == commType);

                    if (entry == null) continue;
                    if (entry.Status == "Completed") continue;
                    if (entry.Status == "AlreadyProcessed") continue;
                    if (entry.Status == "Failed" && entry.RetryCount >= 3) continue;

                    await ExecuteSingleCommissionWithRetryAsync(connection, entry, year, month, jobRunId, userId);

                    // Refresh entry status from DB for accurate in-memory state
                    var refreshed = await connection.QueryFirstOrDefaultAsync<CommissionAutomationLogEntry>(
                        @"SELECT id AS Id, status AS Status, retry_count AS RetryCount,
                                 error_message AS ErrorMessage, progress_pct AS ProgressPct
                          FROM hr_commission_automation_log WHERE id = @Id",
                        new { entry.Id });

                    if (refreshed != null)
                    {
                        entry.Status = refreshed.Status;
                        entry.RetryCount = refreshed.RetryCount;
                    }
                }
            }

            var doneCount            = entries.Count(e => e.Status == "Completed");
            var alreadyProcessedCount = entries.Count(e => e.Status == "AlreadyProcessed");
            var failedCount          = entries.Count(e => e.Status == "Failed");
            await BroadcastLogAsync(jobRunId, failedCount > 0 ? "WARN" : "SUCCESS", "", "", "",
                $"Job finished — {doneCount} completed, {alreadyProcessedCount} already processed, {failedCount} failed out of {entries.Count} total tasks.");

            _logger.LogInformation("Commission automation job finished: jobRunId={JobRunId}", jobRunId);
        }

        private async Task ExecuteSingleCommissionWithRetryAsync(
            MySqlConnection connection,
            CommissionAutomationLogEntry entry,
            int year,
            int month,
            string jobRunId,
            string userId)
        {
            const int MaxRetries = 3;
            int attempt = entry.RetryCount;

            while (attempt < MaxRetries)
            {
                // Mark as Running
                await connection.ExecuteAsync(
                    @"UPDATE hr_commission_automation_log
                      SET status = 'Running', progress_pct = 10,
                          started_at = COALESCE(started_at, NOW()), updated_at = NOW()
                      WHERE id = @Id",
                    new { entry.Id });

                await BroadcastAsync(jobRunId, entry.Id, "Running", 10, null,
                    entry.CityName, entry.CommissionType, attempt);

                await BroadcastLogAsync(jobRunId, "INFO", entry.CommissionType, entry.CityCode, entry.CityName,
                    attempt == 0
                        ? "Starting..."
                        : $"Retrying (attempt {attempt + 1}/{MaxRetries})...");

                try
                {
                    // Build live-progress callback: fires on each milestone inside the payroll service.
                    // Fire-and-forget: broadcasts SignalR update and — on first call (processed=0) —
                    // persists the total_count to the log table so page-refreshes still show the total.
                    int capturedLogId   = entry.Id;
                    string capturedJob  = jobRunId;
                    string capturedCity = entry.CityName;
                    string capturedComm = entry.CommissionType;
                    int capturedRetry   = attempt;

                    Func<int, int, Task> onProgress = async (processed, total) =>
                    {
                        try
                        {
                            // Persist total_count once (when first known)
                            if (processed == 0 && total > 0)
                            {
                                using var updConn = _connectionFactory.CreateConnection() as MySql.Data.MySqlClient.MySqlConnection;
                                await updConn!.OpenAsync();
                                await updConn.ExecuteAsync(
                                    "UPDATE hr_commission_automation_log SET total_count=@T WHERE id=@Id",
                                    new { T = total, Id = capturedLogId });
                            }

                            int pct = total > 0
                                ? Math.Clamp((int)(10 + (double)processed / total * 80), 10, 90)
                                : 10;

                            await BroadcastAsync(capturedJob, capturedLogId, "Running", pct, null,
                                capturedCity, capturedComm, capturedRetry, processed, total);
                        }
                        catch { /* never let a progress error abort the job */ }
                    };

                    var (processedCount, totalCount) = await ExecuteCommissionTypeAsync(entry.CommissionType, entry.CityCode, year, month, userId, onProgress);

                    // Success — build an audit message mirroring AlreadyProcessed format
                    var userName = await connection.ExecuteScalarAsync<string>(
                        "SELECT UserName FROM lcs_users WHERE userID = @UserId",
                        new { UserId = userId });
                    var completedMsg = $"Processed on {DateTime.Now:dd-MMM-yyyy}. \u2014 By: {userId} ({userName ?? userId})";

                    await connection.ExecuteAsync(
                        @"UPDATE hr_commission_automation_log
                          SET status = 'Completed', progress_pct = 100,
                              processed_count = @ProcessedCount, total_count = @TotalCount,
                              completed_at = NOW(), error_message = @Msg, updated_at = NOW()
                          WHERE id = @Id",
                        new { ProcessedCount = processedCount, TotalCount = totalCount, Msg = completedMsg, entry.Id });

                    await BroadcastAsync(jobRunId, entry.Id, "Completed", 100, completedMsg,
                        entry.CityName, entry.CommissionType, attempt, processedCount, totalCount);

                    await BroadcastLogAsync(jobRunId, "SUCCESS", entry.CommissionType, entry.CityCode, entry.CityName,
                        processedCount > 0
                            ? $"Completed successfully — {processedCount:N0} rows processed."
                            : "Completed successfully.");

                    _logger.LogInformation(
                        "[{CommType}] City={City} completed successfully.",
                        entry.CommissionType, entry.CityCode);
                    return;
                }
                catch (Exception ex)
                {
                    var errorMsg = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;

                    if (errorMsg.StartsWith("Already Processed on ", StringComparison.OrdinalIgnoreCase))
                    {
                        await connection.ExecuteAsync(
                            @"UPDATE hr_commission_automation_log
                              SET status = 'AlreadyProcessed', progress_pct = 100,
                                  error_message = @ErrorMessage, completed_at = NOW(), updated_at = NOW()
                              WHERE id = @Id",
                            new { ErrorMessage = errorMsg, entry.Id });

                        await BroadcastAsync(jobRunId, entry.Id, "AlreadyProcessed", 100, errorMsg,
                            entry.CityName, entry.CommissionType, attempt);

                        await BroadcastLogAsync(jobRunId, "WARN", entry.CommissionType, entry.CityCode, entry.CityName,
                            errorMsg);

                        _logger.LogInformation(
                            "[{CommType}] City={City} skipped — {Msg}",
                            entry.CommissionType, entry.CityCode, errorMsg);
                        return;
                    }

                    attempt++;

                    _logger.LogWarning(ex,
                        "[{CommType}] City={City} failed (attempt {Attempt}/{Max}): {Error}",
                        entry.CommissionType, entry.CityCode, attempt, MaxRetries, errorMsg);

                    if (attempt < MaxRetries)
                    {
                        var delaySec = 5 * attempt;
                        await connection.ExecuteAsync(
                            @"UPDATE hr_commission_automation_log
                              SET status = 'Pending', retry_count = @RetryCount, updated_at = NOW()
                              WHERE id = @Id",
                            new { RetryCount = attempt, entry.Id });

                        await BroadcastLogAsync(jobRunId, "WARN", entry.CommissionType, entry.CityCode, entry.CityName,
                            $"Attempt {attempt}/{MaxRetries} failed — retrying in {delaySec}s. Error: {errorMsg}");

                        // Exponential back-off: 5 s, 10 s
                        await Task.Delay(TimeSpan.FromSeconds(delaySec));
                    }
                    else
                    {
                        await connection.ExecuteAsync(
                            @"UPDATE hr_commission_automation_log
                              SET status = 'Failed', retry_count = @RetryCount,
                                  error_message = @ErrorMessage, completed_at = NOW(), updated_at = NOW()
                              WHERE id = @Id",
                            new { RetryCount = attempt, ErrorMessage = errorMsg, entry.Id });

                        await BroadcastAsync(jobRunId, entry.Id, "Failed", 0, errorMsg,
                            entry.CityName, entry.CommissionType, attempt);

                        await BroadcastLogAsync(jobRunId, "ERROR", entry.CommissionType, entry.CityCode, entry.CityName,
                            $"PERMANENTLY FAILED after {MaxRetries} attempts — {errorMsg}");

                        _logger.LogError(
                            "[{CommType}] City={City} permanently failed after {Max} attempts.",
                            entry.CommissionType, entry.CityCode, MaxRetries);
                        return; // Continue pipeline — never abort
                    }
                }
            }
        }

        private async Task<(int processedCount, int totalCount)> ExecuteCommissionTypeAsync(
            string commissionType, string cityCode, int year, int month, string userId,
            Func<int, int, Task>? onProgress = null)
        {
            switch (commissionType)
            {
                case "CashCommission":
                {
                    var model = new CashCommissionViewModel
                    {
                        Year = year, Month = month, CityCode = cityCode, BillingStatus = true
                    };
                    var result = await _payrollService.ProcessCashCommissionAsync(model, userId, onProgress);
                    if (!result.Success)
                        throw new InvalidOperationException(result.Message);
                    return (result.CashRowsInserted + result.VasRowsInserted,
                            result.CashSourceRowsRetrieved + result.VasSourceRowsRetrieved);
                }
                case "CodCommission":
                {
                    var model = new CodCommissionViewModel
                    {
                        Year = year, Month = month, CityCode = cityCode
                    };
                    var result = await _payrollService.ProcessCodCommissionAsync(model, userId, onProgress);
                    if (!result.Success)
                        throw new InvalidOperationException(result.Message);
                    int processed = result.ConsignmentRowsInserted + result.ActivityRowsInserted
                                  + result.ReturnShipmentRowsInserted + result.CommissionRowsInserted;
                    return (processed, processed); // total = processed for single-transaction types
                }
                case "OverLandCommission":
                {
                    var model = new OverLandCommissionViewModel
                    {
                        Year = year, Month = month, CityCode = cityCode,
                        BillingStatus = true, AttendanceStatus = true
                    };
                    var result = await _payrollService.ProcessOverLandCommissionAsync(model, userId, onProgress);
                    if (!result.Success)
                        throw new InvalidOperationException(result.Message);
                    return (result.OleRowsInserted + result.RbiRowsInserted + result.ProcessRowsInserted,
                            result.OleRowsInserted + result.RbiRowsInserted + result.ProcessRowsInserted);
                }
                case "ReturnCodCommission":
                {
                    var model = new ReturnCodCommissionViewModel
                    {
                        Year = year, Month = month, CityCode = cityCode, BillingStatus = true
                    };
                    var result = await _payrollService.ProcessReturnCodCommissionAsync(model, userId, onProgress);
                    if (!result.Success)
                        throw new InvalidOperationException(result.Message);
                    int processed = result.ConsignmentRowsInserted + result.CommissionRowsInserted
                                  + result.ProcessRowsInserted;
                    return (processed, result.SourceRowsRetrieved);
                }
                case "CommissionProcess":
                {
                    var model = new CommissionProcessViewModel
                    {
                        Year = year, Month = month, CityCode = cityCode,
                        BillingStatusConfirmed = true,
                        AttendanceStatusConfirmed = true,
                        AllCommissionTypesConfirmed = true
                    };
                    var (success, message) = await _payrollService.ProcessCommissionAsync(model, userId);
                    if (!success)
                        throw new InvalidOperationException(message);
                    return (0, 0);
                }
                default:
                    throw new ArgumentException($"Unknown commission type: {commissionType}");
            }
        }

        private async Task BroadcastAsync(
            string jobRunId, int logId, string status, int progressPct,
            string? errorMessage, string cityName, string commissionType, int retryCount,
            int processedCount = 0, int totalCount = 0)
        {
            try
            {
                var update = new AutomationProgressUpdate
                {
                    LogId = logId,
                    Status = status,
                    ProgressPct = progressPct,
                    ErrorMessage = errorMessage,
                    CityName = cityName,
                    CommissionType = commissionType,
                    RetryCount = retryCount,
                    ProcessedCount = processedCount,
                    TotalCount = totalCount
                };
                await _hubContext.Clients.Group(jobRunId).SendAsync("progressUpdate", update);
            }
            catch (Exception ex)
            {
                // SignalR failure must never fail the commission processing
                _logger.LogWarning(ex, "SignalR broadcast failed for logId={LogId}. Continuing.", logId);
            }
        }

        private async Task BroadcastLogAsync(
            string jobRunId, string level, string commissionType, string cityCode,
            string cityName, string message)
        {
            try
            {
                await _hubContext.Clients.Group(jobRunId).SendAsync("logEntry", new
                {
                    ts   = DateTime.Now.ToString("HH:mm:ss"),
                    level,
                    comm = commissionType,
                    city = string.IsNullOrEmpty(cityName) ? "" : $"{cityName} ({cityCode})",
                    msg  = message
                });
            }
            catch { /* never let a log broadcast abort the job */ }
        }

        // ─── Pre-flight base-data validation ─────────────────────────────────────────
        // Date range: 21st of previous month → 20th of current month  (matches commission period)

        public async Task<CommissionBaseDataValidationResult> ValidateBaseDataAsync(int year, int month)
        {
            var requiredFrom = new DateTime(year, month, 21).AddMonths(-1);
            var requiredTo   = new DateTime(year, month, 20);

            // Each entry represents one source table that must have data in the commission window.
            // COD and ReturnCOD both read lcs_db.arival via Central_OPS — listed separately so
            // the user can see per-commission status clearly.
            var checks = new List<CommissionTableCheckResult>
            {
                new() { CommissionType = "CashCommission",       Label = "Cash Commission — Billing Details",          TableName = "lcs_billing.billing_details",          ConnectionName = "LHR_Billing",  DateField = "BILLING_DATE" },
                new() { CommissionType = "CashCommission",       Label = "Cash Commission — Retail COD Bookings",      TableName = "lcs.rms_cod_booking",                  ConnectionName = "LHR_Billing",  DateField = "Book_date"    },
                new() { CommissionType = "CodCommission",        Label = "COD Commission — Arrivals",                  TableName = "lcs_db.arival",                        ConnectionName = "Central_OPS",  DateField = "COUR_DATE"    },
                new() { CommissionType = "OverLandCommission",   Label = "OverLand Commission — Billing Details",      TableName = "lcs_billing_download.billing_details", ConnectionName = "MIS",          DateField = "billing_date" },
                new() { CommissionType = "ReturnCodCommission",  Label = "Return COD Commission — Arrivals",           TableName = "lcs_db.arival",                        ConnectionName = "Central_OPS",  DateField = "COUR_DATE"    },
            };

            // Run all checks in parallel for speed
            await Task.WhenAll(checks.Select(c => CheckSourceTableAsync(c, requiredFrom, requiredTo)));

            return new CommissionBaseDataValidationResult
            {
                IsValid      = checks.All(c => c.ConnectionAvailable && c.HasData),
                Year         = year,
                Month        = month,
                RequiredFrom = requiredFrom,
                RequiredTo   = requiredTo,
                TableChecks  = checks
            };
        }

        private async Task CheckSourceTableAsync(
            CommissionTableCheckResult check, DateTime from, DateTime to)
        {
            var connStr = _configuration.GetConnectionString(check.ConnectionName);
            if (string.IsNullOrWhiteSpace(connStr))
            {
                check.ConnectionAvailable = false;
                check.ConnectionError     = $"Connection string '{check.ConnectionName}' is not configured in appsettings.";
                return;
            }

            try
            {
                using var conn = new MySqlConnection(connStr);
                await conn.OpenAsync();
                check.ConnectionAvailable = true;

                var count = await conn.QueryFirstAsync<long>(
                    $"SELECT COUNT(*) FROM (SELECT 1 FROM {check.TableName} WHERE {check.DateField} BETWEEN @From AND @To LIMIT 1) AS _chk",
                    new { From = from, To = to },
                    commandTimeout: 120);

                check.RowCount = count;
                check.HasData  = count > 0;
            }
            catch (Exception ex)
            {
                check.ConnectionAvailable = false;
                check.ConnectionError     = ex.Message.Length > 250 ? ex.Message[..250] : ex.Message;
                _logger.LogWarning("Pre-flight check failed for {Table} on {Conn}: {Error}",
                    check.TableName, check.ConnectionName, check.ConnectionError);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────────

        public async Task<CommissionAutomationDashboardViewModel> GetDashboardAsync(int year, int month)
        {
            using var connection = _connectionFactory.CreateConnection() as MySqlConnection
                ?? throw new InvalidOperationException("Cannot create database connection.");
            await connection.OpenAsync();

            var entries = (await connection.QueryAsync<CommissionAutomationLogEntry>(
                @"SELECT id AS Id, job_run_id AS JobRunId, year AS Year, month AS Month,
                         commission_type AS CommissionType, city_code AS CityCode, city_name AS CityName,
                         status AS Status, progress_pct AS ProgressPct, started_at AS StartedAt,
                         completed_at AS CompletedAt, error_message AS ErrorMessage,
                         retry_count AS RetryCount, processed_count AS ProcessedCount,
                         total_count AS TotalCount, created_at AS CreatedAt, updated_at AS UpdatedAt
                  FROM hr_commission_automation_log
                  WHERE year = @Year AND month = @Month
                  ORDER BY city_name ASC, id ASC",
                new { Year = year, Month = month })).ToList();

            // Fetch zone name for each city that appears in the log entries
            var cityCodes = entries.Select(e => e.CityCode).Distinct().ToList();
            var cityZones = new Dictionary<string, string>();
            if (cityCodes.Any())
            {
                var zoneRows = await connection.QueryAsync<(string CityCode, string ZoneName)>(
                    @"SELECT c.Code AS CityCode, COALESCE(z.FullName, 'N/A') AS ZoneName
                      FROM hr_city c
                      LEFT JOIN hr_regionalzones z ON z.Code = c.RZoneCode
                      WHERE c.Code IN @Codes",
                    new { Codes = cityCodes });

                foreach (var row in zoneRows)
                    cityZones[row.CityCode] = row.ZoneName;
            }

            var currentYear = DateTime.Now.Year;

            return new CommissionAutomationDashboardViewModel
            {
                Year = year,
                Month = month,
                JobRunId = entries.FirstOrDefault()?.JobRunId,
                Entries = entries,
                IsRunning = entries.Any(e => e.Status == "Running"),
                AvailableYears = Enumerable.Range(currentYear - 2, 4).ToList(),
                CityZones = cityZones
            };
        }
    }
}
