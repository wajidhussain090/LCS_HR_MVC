using System;
using System.Collections.Generic;

namespace LCS_HR_MVC.Models
{
    public class CommissionAutomationLogEntry
    {
        public int Id { get; set; }
        public string JobRunId { get; set; } = string.Empty;
        public int Year { get; set; }
        public int Month { get; set; }
        public string CommissionType { get; set; } = string.Empty;
        public string CityCode { get; set; } = string.Empty;
        public string CityName { get; set; } = string.Empty;
        public string Status { get; set; } = "Pending";
        public int ProgressPct { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
        public string? ErrorMessage { get; set; }
        public int RetryCount { get; set; }
        public int ProcessedCount { get; set; }
        public int TotalCount { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
    }

    public class AutomationProgressUpdate
    {
        public int LogId { get; set; }
        public string Status { get; set; } = string.Empty;
        public int ProgressPct { get; set; }
        public string? ErrorMessage { get; set; }
        public string CityName { get; set; } = string.Empty;
        public string CommissionType { get; set; } = string.Empty;
        public int RetryCount { get; set; }
        public int ProcessedCount { get; set; }
        public int TotalCount { get; set; }
    }

    // ─── Pre-flight base-data validation ───────────────────────────────────────

    public class CommissionBaseDataValidationResult
    {
        public bool IsValid { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public DateTime RequiredFrom { get; set; }
        public DateTime RequiredTo { get; set; }
        public List<CommissionTableCheckResult> TableChecks { get; set; } = new();
    }

    public class CommissionTableCheckResult
    {
        public string CommissionType { get; set; } = "";   // e.g. "CashCommission"
        public string Label { get; set; } = "";            // human-readable
        public string TableName { get; set; } = "";        // schema.table
        public string ConnectionName { get; set; } = "";   // appsettings key
        public string DateField { get; set; } = "";
        public bool ConnectionAvailable { get; set; }
        public bool HasData { get; set; }
        public long RowCount { get; set; }
        public string? ConnectionError { get; set; }
    }

    // ────────────────────────────────────────────────────────────────────────────

    public class CommissionAutomationDashboardViewModel
    {
        public int Year { get; set; }
        public int Month { get; set; }
        public string? JobRunId { get; set; }
        public List<CommissionAutomationLogEntry> Entries { get; set; } = new();
        public bool IsRunning { get; set; }
        public List<int> AvailableYears { get; set; } = new();
        // cityCode → zoneName  (populated by GetDashboardAsync)
        public Dictionary<string, string> CityZones { get; set; } = new();
    }
}
