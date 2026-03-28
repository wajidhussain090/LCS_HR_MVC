using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using Dapper;
using LCS_HR_MVC.Models.Payroll;
using MySql.Data.MySqlClient;

namespace LCS_HR_MVC.Services
{
    public partial class PayrollService
    {
        private const int CommissionStartDay = 21;
        private const int CommissionEndDay = 20;
        private const int CommissionStartDiff = -1;

        public async Task<CommissionProcessPreviewResult> PreviewCommissionProcessAsync(
            int year,
            int month,
            string cityCode,
            string currentUserId)
        {
            using var connection = _connectionFactory.CreateConnection() as MySqlConnection;
            if (connection == null)
            {
                throw new ArgumentException("Database error");
            }

            await connection.OpenAsync();
            await connection.ExecuteAsync("SET SESSION TRANSACTION ISOLATION LEVEL READ COMMITTED;");

            var baseline = await CaptureCommissionPreviewBaselineAsync(connection, year, month, cityCode);

            using var transaction = await connection.BeginTransactionAsync();
            try
            {
                var result = await ProcessCommissionInternalAsync(connection, transaction, year, month, cityCode, currentUserId);
                await transaction.RollbackAsync();
                result.RollbackIntegrityPreserved = await VerifyCommissionPreviewBaselineAsync(connection, year, month, cityCode, baseline);
                return result;
            }
            catch
            {
                try
                {
                    await transaction.RollbackAsync();
                }
                catch
                {
                }

                throw;
            }
        }

        private async Task<CommissionProcessPreviewResult> ProcessCommissionInternalAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            int year,
            int month,
            string cityCode,
            string currentUserId,
            bool billingStatusConfirmed = true,
            bool attendanceStatusConfirmed = true,
            bool allCommissionTypesConfirmed = true)
        {
            await EnsureProcessesOpenAsync(connection, year, month, cityCode);

            var info = await connection.QueryFirstOrDefaultAsync(
                @"SELECT t.CreatedDate AS ProcessedDate, t.CreatedBy, u.UserName
                  FROM hr_commissionprocess t
                  LEFT JOIN lcs_users u ON u.userID = t.CreatedBy
                  WHERE t.Year = @Year AND t.Month = @Month AND t.citycode = @CityCode
                  ORDER BY t.CreatedDate DESC LIMIT 1",
                new { Year = year, Month = month, CityCode = cityCode },
                transaction,
                commandTimeout: 30);
            if (info?.ProcessedDate != null)
            {
                throw new ArgumentException($"Already Processed on {((DateTime)info.ProcessedDate):dd-MMM-yyyy}.{BuildProcessedByInfo(info.CreatedBy?.ToString(), info.UserName?.ToString())}");
            }

            var context = await LoadCommissionProcessContextAsync(connection, transaction, year, month, cityCode, currentUserId);
            await DeleteCommissionRecordsAsync(connection, transaction, year, month, cityCode);

            var result = new CommissionProcessPreviewResult
            {
                Year = year,
                Month = month,
                CityCode = cityCode,
                EmployeeRouteCount = context.EmployeeRoutes.Rows.Count
            };

            var cashRows = BuildCommissionProcessRows(connection, year, month, cityCode, currentUserId, context, result);
            await ProcessOleRecordsAsync(connection, transaction, year, month, cityCode, currentUserId, context, cashRows, result);
            result.AcknowledgmentRowsInserted = await InsertCommissionAcknowledgmentAsync(
                connection,
                transaction,
                currentUserId,
                billingStatusConfirmed,
                attendanceStatusConfirmed,
                allCommissionTypesConfirmed);

            return result;
        }

        private static async Task<int> InsertCommissionAcknowledgmentAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            string currentUserId,
            bool billingStatusConfirmed,
            bool attendanceStatusConfirmed,
            bool allCommissionTypesConfirmed)
        {
            return await connection.ExecuteAsync(
                @"INSERT INTO hr_acknowledgment
                  VALUES (3, @UserId, NOW(), @Billing, @Attendance, @AllCommissionTypes, NULL)",
                new
                {
                    UserId = currentUserId,
                    Billing = billingStatusConfirmed,
                    Attendance = attendanceStatusConfirmed,
                    AllCommissionTypes = allCommissionTypesConfirmed
                },
                transaction);
        }

        private async Task<CommissionProcessContext> LoadCommissionProcessContextAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            int year,
            int month,
            string cityCode,
            string currentUserId)
        {
            bool cityAllowed = await connection.ExecuteScalarAsync<int>(
                @"SELECT COUNT(*)
                  FROM lcs_user_location
                  WHERE userid = @UserId
                    AND city_code = @CityCode",
                new
                {
                    UserId = currentUserId,
                    CityCode = cityCode
                },
                transaction) > 0;

            if (!cityAllowed)
            {
                throw new ArgumentException("You are not allowed to process commission for the selected city.");
            }

            var salaryDate = new DateTime(year, month, DateTime.DaysInMonth(year, month));

            var dtRates = DAL.ExecuteDataTable(connection, CommandType.Text, "SELECT * FROM hr_comm_insentives hci");
            var dtRatesNew = DAL.ExecuteDataTable(connection, CommandType.Text, "SELECT p.RateID,p.Type,p.Rate,p.RateType,p.IsPercent FROM hr_commissionpolicy p WHERE p.IsDeleted = 0;");

            if (dtRates.Rows.Count == 0 || dtRatesNew.Rows.Count == 0)
            {
                throw new ArgumentException("Commission Rates not defined.");
            }

            var employeeRoutes = DAL.ExecuteDataTable(
                connection,
                CommandType.Text,
                @"SELECT
                      erc.RouteCode,
                      erc.citycode,
                      erc.emp_no,
                      hrh.porter_comm AS Porter,
                      IFNULL(erc.CodeType,1) AS CodeType,
                      RBIExclude
                  FROM hr_employeeroutecode erc
                  LEFT JOIN hr_routecodes_hdr hrh
                    ON erc.RouteCode = hrh.RouteCode
                   AND erc.citycode = hrh.CityCode
                  WHERE IFNULL(erc.CodeType,0) NOT IN (3,10,11)
                    AND erc.citycode = @CityCode
                    AND @SalaryDate BETWEEN erc.fromdate AND IFNULL(erc.todate,'2099-08-28')",
                new MySqlParameter("@SalaryDate", salaryDate),
                new MySqlParameter("@CityCode", cityCode));

            if (employeeRoutes.Rows.Count == 0)
            {
                throw new ArgumentException("Couriers not found in selected city.");
            }

            var stationId = await connection.ExecuteScalarAsync<string>(
                @"SELECT hc.station_id
                  FROM hr_city hc
                  WHERE hc.Code = @CityCode",
                new { CityCode = cityCode },
                transaction);

            if (string.IsNullOrWhiteSpace(stationId))
            {
                throw new ArgumentException("Station ID is not define for the selected city");
            }

            var locationIds = (await connection.QueryAsync<string>(
                @"SELECT DISTINCT lm.GlLocationId
                  FROM lcs_hr.hr_locationmapping lm
                  WHERE lm.GlLocationId IN (
                      SELECT l.LocationID
                      FROM lcs_setup.locations l
                      WHERE l.BILLINGCITYID = (
                          SELECT c.station_id
                          FROM lcs_hr.hr_city c
                          WHERE c.Code = @CityCode
                      )
                  )",
                new { CityCode = cityCode },
                transaction)).ToList();

            if (locationIds.Count == 0)
            {
                throw new ArgumentException("Location ID is not define for the selected city");
            }

            DataTable zoneInfo;
            using (var billingConn = await OpenExternalCodConnectionAsync("LHR_Billing"))
            {
                zoneInfo = DAL.ExecuteDataTable(
                    billingConn,
                    CommandType.Text,
                    @"SELECT c.OVERLAND_ZONE, zc.color_zone
                      FROM lcs.city c
                      LEFT JOIN lcs_billing.zone_color zc ON c.ZONE_ID = zc.city_id
                      WHERE c.CITY_ID = @StationId",
                    new MySqlParameter("@StationId", stationId));
            }

            if (zoneInfo.Rows.Count == 0)
            {
                throw new ArgumentException("Zone not found.");
            }

            return new CommissionProcessContext
            {
                Year = year,
                Month = month,
                CityCode = cityCode,
                SalaryDate = salaryDate,
                StationId = stationId,
                LocationIdsCsv = string.Join(",", locationIds),
                OverlandZone = Convert.ToString(zoneInfo.Rows[0][0], CultureInfo.InvariantCulture) ?? string.Empty,
                OvernightZone = Convert.ToString(zoneInfo.Rows[0][1], CultureInfo.InvariantCulture) ?? string.Empty,
                EmployeeRoutes = employeeRoutes
            };
        }

        private static async Task DeleteCommissionRecordsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            int year,
            int month,
            string cityCode)
        {
            await connection.ExecuteAsync(
                @"DELETE FROM hr_commissionprocess
                  WHERE month = @Month
                    AND year = @Year
                    AND citycode = @CityCode",
                new
                {
                    Month = month,
                    Year = year,
                    CityCode = cityCode
                },
                transaction);
        }

        private DataTable BuildCommissionProcessRows(
            MySqlConnection connection,
            int year,
            int month,
            string cityCode,
            string currentUserId,
            CommissionProcessContext context,
            CommissionProcessPreviewResult result)
        {
            var data = LCS.GetDataTableSchema(connection, "hr_commissionprocess").Tables[0];
            var sourceData = BuildCommissionSourceDataSet(connection, context);

            result.CashRowsGenerated = context.EmployeeRoutes.Rows.Count;

            foreach (DataRow routeRow in context.EmployeeRoutes.Rows)
            {
                var routeCode = Convert.ToString(routeRow["RouteCode"], CultureInfo.InvariantCulture) ?? string.Empty;
                var newRow = data.NewRow();

                newRow["Year"] = year;
                newRow["Month"] = month;
                newRow["citycode"] = cityCode;
                newRow["Cour_id"] = routeCode;
                newRow["emp_no"] = Convert.ToString(routeRow["Emp_No"], CultureInfo.InvariantCulture) ?? string.Empty;
                newRow["DOM_CREDIT"] = FirstCommissionValue(sourceData.Tables["Dom_Cr"], routeCode, 2);
                newRow["LOCAL_CREDIT"] = FirstCommissionValue(sourceData.Tables["Lcl_Cr"], routeCode, 2);
                newRow["LOCAL_DLD"] = FirstCommissionValue(sourceData.Tables["LOC_Delivery"], routeCode, 2);
                newRow["DomesticDelivery"] = FirstCommissionValue(sourceData.Tables["DOM_Delivery"], routeCode, 2);
                newRow["INTL_CREDIT"] = FirstCommissionValue(sourceData.Tables["Intl_Cr"], routeCode, 2);
                newRow["COD"] = FirstCommissionValue(sourceData.Tables["COD"], routeCode, 2);
                newRow["OVERNIGHT"] = 0m;
                newRow["YB1KG"] = SumCommissionValue(sourceData.Tables["YELLOWBOX1KG"], routeCode, "Base_Com");
                newRow["YB2KG"] = SumCommissionValue(sourceData.Tables["YELLOWBOX2KG"], routeCode, "Base_Com");
                newRow["YB5KG"] = SumCommissionValue(sourceData.Tables["YELLOWBOX5KG"], routeCode, "Base_Com");
                newRow["YB10KG"] = SumCommissionValue(sourceData.Tables["YELLOWBOX10KG"], routeCode, "Base_Com");
                newRow["YB15KG"] = SumCommissionValue(sourceData.Tables["YELLOWBOX15KG"], routeCode, "Base_Com");
                newRow["YB25KG"] = SumCommissionValue(sourceData.Tables["YELLOWBOX25KG"], routeCode, "Base_Com");
                newRow["FLAYER"] = SumCommissionValue(sourceData.Tables["FLAYER"], routeCode, "Base_Com");
                newRow["DETAIN"] = SumCommissionValue(sourceData.Tables["ECONOMY"], routeCode, "Base_Com");
                newRow["OVERLAND"] = SumCommissionValue(sourceData.Tables["OVERLAND"], routeCode, "Base_Com");
                newRow["PREPAID"] = 0m;
                newRow["LOVELINE"] = SumCommissionValue(sourceData.Tables["LOVELINE"], routeCode, "Base_Com");
                newRow["INTL_CASH"] = 0m;
                newRow["MOFA_OTO"] = SumCommissionValue(sourceData.Tables["MOFA_OFFICE_TO_OFFICE"], routeCode, "Base_Com");
                newRow["MOFA_OTD"] = SumCommissionValue(sourceData.Tables["MOFA_OFFICE_TO_DOORSTEP"], routeCode, "Base_Com");
                newRow["Rms_Cod_Booking"] = 0m;
                newRow["CASH_EXP_BKG_UpTo_2Kg"] = 0m;
                newRow["CASH_EXP_BKG_Above_2Kg"] = 0m;
                newRow["CASH_Leop_BOX_Above_2Kg"] = 0m;
                newRow["CASH_Economy_Booking"] = 0m;
                newRow["CASH_OLE_Booking"] = 0m;
                newRow["Insurance_Com"] = SumCommissionValue(sourceData.Tables["Insurance_Com"], routeCode, "Ins_Com");
                newRow["AllInOne"] = SumCommissionValue(sourceData.Tables["AllInOne"], routeCode, "Base_Com");
                newRow["DocumnetCare"] = SumCommissionValue(sourceData.Tables["DocumnetCare"], routeCode, "Base_Com");
                newRow["MTD"] = SumCommissionValue(sourceData.Tables["MTD"], routeCode, "MTD_Com");
                newRow["VAS"] = SumCommissionValue(sourceData.Tables["VAS"], routeCode, "Vas_Com");
                newRow["IntlDox"] = SumCommissionValue(sourceData.Tables["IntlDox"], routeCode, "Base_Com");
                newRow["IntlEconomy"] = SumCommissionValue(sourceData.Tables["IntlEconomy"], routeCode, "Base_Com");
                newRow["IntlParcel"] = SumCommissionValue(sourceData.Tables["IntlParcel"], routeCode, "Base_Com");
                newRow["ONUpto1kg"] = SumCommissionValue(sourceData.Tables["ONUpto1kg"], routeCode, "Base_Com");
                newRow["ONAbove1kg"] = SumCommissionValue(sourceData.Tables["ONAbove1kg"], routeCode, "Base_Com");
                newRow["ONUpto1kgRetailCOD"] = SumCommissionValue(sourceData.Tables["ONUpto1kgRetailCOD"], routeCode, "Base_Com");
                newRow["ONAbove1kgRetailCOD"] = SumCommissionValue(sourceData.Tables["ONAbove1kgRetailCOD"], routeCode, "Base_Com");
                newRow["EconomyRetail"] = SumCommissionValue(sourceData.Tables["EconomyRetail"], routeCode, "Base_Com");
                newRow["YB1KGRetail"] = SumCommissionValue(sourceData.Tables["YB1KGRetail"], routeCode, "Base_Com");
                newRow["YB2KGRetail"] = SumCommissionValue(sourceData.Tables["YB2KGRetail"], routeCode, "Base_Com");
                newRow["YB5KGRetail"] = SumCommissionValue(sourceData.Tables["YB5KGRetail"], routeCode, "Base_Com");
                newRow["YB10KGRetail"] = SumCommissionValue(sourceData.Tables["YB10KGRetail"], routeCode, "Base_Com");
                newRow["YB15KGRetail"] = SumCommissionValue(sourceData.Tables["YB15KGRetail"], routeCode, "Base_Com");
                newRow["YB25KGRetail"] = SumCommissionValue(sourceData.Tables["YB25KGRetail"], routeCode, "Base_Com");
                newRow["MyCollect"] = SumCommissionValue(sourceData.Tables["MyCollect"], routeCode, "Base_Com");
                newRow["Attestation"] = SumCommissionValue(sourceData.Tables["Attestation"], routeCode, "Base_Com");
                newRow["Retail_Deduction"] = 0m;
                newRow["Credit_Debit_Card"] = SumCommissionValue(sourceData.Tables["Credit_Debit_Card"], routeCode, "Base_Com");
                newRow["ECommerce_Zero_COD"] = SumCommissionValue(sourceData.Tables["ECommerce_Zero_COD"], routeCode, "Base_Com");
                newRow["Passport"] = SumCommissionValue(sourceData.Tables["Passport"], routeCode, "Base_Com");
                newRow["CNIC_Card"] = SumCommissionValue(sourceData.Tables["CNIC_Card"], routeCode, "Base_Com");
                newRow["Return_E_Com"] = SumCommissionValue(sourceData.Tables["Return_E_Com"], routeCode, "OleCommission");
                newRow["Pickup_Leopard"] = SumCommissionValue(sourceData.Tables["Pickup_Leopard"], routeCode, "Base_Com");
                newRow["COD_Bonus"] = SumCommissionValue(sourceData.Tables["COD_Bonus"], routeCode, "Base_Com");
                newRow["COD_Deduction"] = SumCommissionValue(sourceData.Tables["COD_Deduction"], routeCode, "Base_Com");
                newRow["CreatedBy"] = currentUserId;
                newRow["CreatedDate"] = DateTime.Now;
                data.Rows.Add(newRow);
            }

            return data;
        }

        private DataSet BuildCommissionSourceDataSet(MySqlConnection connection, CommissionProcessContext context)
        {
            var (fromDate, toDate) = GetCommissionPeriod(context.Year, context.Month);
            var query = new StringBuilder();

            AppendCommissionSourceQueriesCore(query, context);
            AppendCommissionSourceQueriesExtension(query, context);

            var ds = DAL.ExecuteDataset(
                connection,
                CommandType.Text,
                query.ToString(),
                new MySqlParameter("@todate", fromDate),
                new MySqlParameter("@fromdate", toDate),
                new MySqlParameter("@stationid", context.StationId),
                new MySqlParameter("@Overnight_Zone", context.OvernightZone),
                new MySqlParameter("@Overland_Zone", context.OverlandZone),
                new MySqlParameter("@month", context.Month),
                new MySqlParameter("@year", context.Year),
                new MySqlParameter("@city", context.CityCode));

            var tableNames = new[]
            {
                "Dom_Cr", "Lcl_Cr", "Intl_Cr", "Porter", "COD", "OVERNIGHT", "YELLOWBOX1KG", "YELLOWBOX2KG",
                "YELLOWBOX5KG", "YELLOWBOX10KG", "YELLOWBOX25KG", "FLAYER", "ECONOMY", "OVERLAND", "PREPAID",
                "LOVELINE", "INTERNATIONAL", "LOC_Delivery", "DOM_Delivery", "MOFA_OFFICE_TO_OFFICE",
                "MOFA_OFFICE_TO_DOORSTEP", "YELLOWBOX15KG", "rmsCodBooking", "RBI_CashExpressBooking",
                "RBI_Cash_LEOPARDS_BOX_Booking_Above2KG", "RBI_ECONOMY_BOOKING", "RBI_OLE_BOOKING", "AllInOne",
                "DocumnetCare", "MTD", "VAS", "IntlDox", "IntlEconomy", "IntlParcel", "ONUpto1kg", "ONAbove1kg",
                "ONUpto1kgRetailCOD", "ONAbove1kgRetailCOD", "EconomyRetail", "YB1KGRetail", "YB2KGRetail",
                "YB5KGRetail", "YB10KGRetail", "YB15KGRetail", "YB25KGRetail", "MyCollect", "Attestation",
                "Insurance_Com", "Credit_Debit_Card", "ECommerce_Zero_COD", "Passport", "CNIC_Card", "Return_E_Com",
                "Pickup_Leopard", "COD_Bonus", "COD_Deduction"
            };

            for (int index = 0; index < tableNames.Length && index < ds.Tables.Count; index++)
            {
                ds.Tables[index].TableName = tableNames[index];
            }

            return ds;
        }

        private async Task ProcessOleRecordsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            int year,
            int month,
            string cityCode,
            string currentUserId,
            CommissionProcessContext context,
            DataTable cashRows,
            CommissionProcessPreviewResult result)
        {
            var objOleDispatchProper = (await connection.QueryAsync<OLECommission>(
                $@"SELECT `GlLocationId`, SUM(`OleCommission`) AS OleCommission
                   FROM `hr_olecommissionprocess`
                   WHERE YEAR = @Year AND MONTH = @Month AND RateId = 2
                     AND `GlLocationId` IN ({context.LocationIdsCsv})
                   GROUP BY `GlLocationId`",
                new { Year = year, Month = month },
                transaction,
                commandTimeout: 120)).ToList();

            var objOleTransitDispatch = (await connection.QueryAsync<OLECommission>(
                $@"SELECT `GlLocationId`, SUM(`OleCommission`) AS OleCommission
                   FROM `hr_olecommissionprocess`
                   WHERE YEAR = @Year AND MONTH = @Month AND RateId = 3
                     AND `GlLocationId` IN ({context.LocationIdsCsv})
                   GROUP BY `GlLocationId`",
                new { Year = year, Month = month },
                transaction,
                commandTimeout: 120)).ToList();

            var objOleDeliveryOps = (await connection.QueryAsync<OLECommission>(
                $@"SELECT `GlLocationId`, SUM(`OleCommission`) AS OleCommission
                   FROM `hr_olecommissionprocess`
                   WHERE YEAR = @Year AND MONTH = @Month AND RateId = 4
                     AND `GlLocationId` IN ({context.LocationIdsCsv})
                   GROUP BY `GlLocationId`",
                new { Year = year, Month = month },
                transaction,
                commandTimeout: 120)).ToList();

            var oleCreditBooking = (await connection.QueryAsync<OLECommission>(
                $@"SELECT RateID, `CourierID`, rt.`Emp_No`, `GlLocationId`, OleCommission
                   FROM `hr_olecommissionprocess` cp
                   INNER JOIN `hr_employeeroutecode` rt
                     ON rt.`RouteCode` = cp.`CourierID`
                    AND ToDate IS NULL
                    AND cp.`GlLocationId` = rt.`LocationId`
                   WHERE IFNULL(rt.CodeType, 0) IN (9)
                     AND YEAR = @Year AND MONTH = @Month AND RateId = 1
                     AND `GlLocationId` IN ({context.LocationIdsCsv})",
                new { Year = year, Month = month },
                transaction,
                commandTimeout: 120)).ToList();

            var oleDelivery = (await connection.QueryAsync<OLECommission>(
                $@"SELECT RateID, `CourierID`, rt.`Emp_No`, `GlLocationId`, OleCommission
                   FROM `hr_olecommissionprocess` cp
                   INNER JOIN `hr_employeeroutecode` rt
                     ON rt.`RouteCode` = cp.`CourierID`
                    AND ToDate IS NULL
                    AND cp.`GlLocationId` = rt.`LocationId`
                   WHERE IFNULL(rt.CodeType, 0) NOT IN (3, 10, 11)
                     AND YEAR = @Year AND MONTH = @Month AND RateId = 5
                     AND `GlLocationId` IN ({context.LocationIdsCsv})",
                new { Year = year, Month = month },
                transaction,
                commandTimeout: 120)).ToList();

            var corporateRbi = (await connection.QueryAsync<OLECommission>(
                $@"SELECT DISTINCT RateID, `CourierID`, rt.`Emp_No`, `GlLocationId`, OleCommission
                   FROM `hr_olecommissionprocess` cp
                   INNER JOIN `hr_employeeroutecode` rt
                     ON rt.`RouteCode` = cp.`CourierID`
                    AND ToDate IS NULL
                    AND cp.`GlLocationId` = rt.`LocationId`
                   WHERE IFNULL(rt.CodeType, 0) NOT IN (3, 10, 11)
                     AND YEAR = @Year AND MONTH = @Month
                     AND RateId IN (8, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95)
                     AND `GlLocationId` IN ({context.LocationIdsCsv})",
                new { Year = year, Month = month },
                transaction,
                commandTimeout: 120)).ToList();

            int days = DateTime.DaysInMonth(year, month);
            var allEmployees = await LoadCommissionEmployeePopulationAsync(connection, transaction, year, month, days, context.LocationIdsCsv);

            foreach (var item in oleCreditBooking)
            {
                allEmployees.Add(new OLEEmpList
                {
                    Emp_no = item.Emp_No,
                    Cour_id = item.CourierID,
                    OLE_Credit_Booking = item.OleCommission
                });
            }

            foreach (var item in oleDelivery)
            {
                allEmployees.Add(new OLEEmpList
                {
                    Emp_no = item.Emp_No,
                    Cour_id = item.CourierID,
                    OLE_Delivery = item.OleCommission
                });
            }

            DistributeOleLocationCommission(allEmployees, objOleDispatchProper, 2, (employee, amount) => employee.OLEDispatchProperAmount = amount);
            DistributeOleLocationCommission(allEmployees, objOleTransitDispatch, 3, (employee, amount) => employee.OLETransitDispatchAmount = amount);
            DistributeOleLocationCommission(allEmployees, objOleDeliveryOps, 4, (employee, amount) => employee.OLEDeliveryOPSAmount = amount);

            AppendCorporateRbiRows(allEmployees, corporateRbi);

            allEmployees = AggregateEmployeeCommission(allEmployees);
            MergeCashRowsIntoEmployees(allEmployees, cashRows);

            await InsertCommissionRowsAsync(connection, transaction, allEmployees, year, month, cityCode, currentUserId);

            var adjustments = BuildCommissionAdjustments(allEmployees, year, month, cityCode, currentUserId);
            await ReplaceCommissionAdjustmentsAsync(connection, transaction, adjustments, year, month, cityCode);

            result.CommissionRowsInserted = allEmployees.Count;
            result.AdjustmentRowsInserted = adjustments.Count;
            result.TotalCommissionAmount = allEmployees.Sum(CalculateCommissionTotal);
            result.Employees = BuildCommissionPreviewEmployees(allEmployees, adjustments);
        }

        private static async Task<List<OLEEmpList>> LoadCommissionEmployeePopulationAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            int year,
            int month,
            int days,
            string locationIdsCsv)
        {
            var rows = await connection.QueryAsync<OLEEmpList>(
                $@"SELECT
                        NULL AS Cour_id,
                        NULL AS CodeType,
                        el.Emp_no,
                        l.`LocationId`,
                        ((@Days - att.`Sundays` + att.`adjustmentAbsent`) - att.`Absents`) AS WD,
                        el.`IsEligible`,
                        CommissionId
                    FROM `hr_empcommissioneligibility` el
                    INNER JOIN lcs_hr.`hr_employeelocationdetails` l
                        ON el.`Emp_no` = l.`Emp_No`
                       AND l.`ToDate` IS NULL
                    INNER JOIN `hr_employeeattendanceprocess` att
                        ON att.`emp_no` = el.`Emp_no`
                       AND YEAR = @Year
                       AND MONTH = @Month
                    WHERE `CommissionId` IN (2, 3, 4)
                      AND `IsEligible` = TRUE
                      AND l.`LocationId` IN ({locationIdsCsv})

                    UNION ALL

                    SELECT
                        rt.`RouteCode` AS Cour_id,
                        IFNULL(rt.CodeType, 1) AS CodeType,
                        e.EMP_NO AS Emp_no,
                        l.LocationId,
                        ((@Days - att.`Sundays` + att.`adjustmentAbsent`) - att.`Absents`) AS WD,
                        IF(d.`Courier_Dept` = 'Y', cast_to_bit(1), cast_to_bit(0)) AS `IsEligible`,
                        0 AS `CommissionId`
                    FROM lcs_hr.hr_employeepersonaldetail e
                    INNER JOIN lcs_hr.`hr_employeelocationdetails` l
                        ON e.EMP_NO = l.`Emp_No`
                       AND l.`ToDate` IS NULL
                    INNER JOIN `hr_employeedepartmentdetails` dp
                        ON dp.`Emp_No` = e.EMP_NO
                       AND dp.ToDate IS NULL
                    INNER JOIN `hr_subdepartment` d
                        ON d.`SDID` = dp.`DeptCode`
                    LEFT OUTER JOIN `hr_employeeroutecode` rt
                        ON rt.`Emp_No` = e.`Emp_no`
                       AND rt.ToDate IS NULL
                       AND l.`LocationId` = rt.`LocationId`
                    LEFT JOIN `hr_employeeattendanceprocess` att
                        ON att.`emp_no` = e.EMP_NO
                       AND YEAR = @Year
                       AND MONTH = @Month
                    WHERE IFNULL(rt.CodeType, 0) NOT IN (3, 10, 11)
                      AND e.left_date IS NULL
                      AND l.`LocationId` IN ({locationIdsCsv})",
                new
                {
                    Year = year,
                    Month = month,
                    Days = days
                },
                transaction,
                commandTimeout: 300);

            return rows.ToList();
        }

        private static void DistributeOleLocationCommission(
            List<OLEEmpList> allEmployees,
            IEnumerable<OLECommission> source,
            int commissionId,
            Action<OLEEmpList, decimal> assignAmount)
        {
            foreach (var item in source)
            {
                var employees = allEmployees
                    .Where(employee => employee.LocationId == item.GlLocationId && employee.CommissionId == commissionId)
                    .ToList();

                if (employees.Count == 0)
                {
                    continue;
                }

                int totalWorkingDays = employees.Sum(employee => employee.WD);
                if (totalWorkingDays <= 0)
                {
                    continue;
                }

                decimal amountPerDay = item.OleCommission / totalWorkingDays;
                employees.ForEach(employee => assignAmount(employee, employee.WD * amountPerDay));
            }
        }

        private static void AppendCorporateRbiRows(List<OLEEmpList> allEmployees, IEnumerable<OLECommission> corporateRbi)
        {
            foreach (var item in corporateRbi)
            {
                allEmployees.Add(new OLEEmpList
                {
                    Emp_no = item.Emp_No,
                    Cour_id = item.CourierID,
                    INTL_CREDIT = item.RateID == 8 ? item.OleCommission : 0m,
                    CEB_Upto_2KG = item.RateID == 75 ? item.OleCommission : 0m,
                    CEB_Above_2KG = item.RateID == 76 ? item.OleCommission : 0m,
                    ECON_Credit_Booking = item.RateID == 77 ? item.OleCommission : 0m,
                    OLE_CORP_Booking = item.RateID == 78 ? item.OleCommission : 0m,
                    CEB_Upto_2KG_Exis = item.RateID == 84 ? item.OleCommission : 0m,
                    CEB_Upto_2KG_New = item.RateID == 85 ? item.OleCommission : 0m,
                    CEB_Above_2Kg_Exis = item.RateID == 86 ? item.OleCommission : 0m,
                    CEB_Above_2Kg_New = item.RateID == 87 ? item.OleCommission : 0m,
                    ECON_Credit_Booking_Exis = item.RateID == 88 ? item.OleCommission : 0m,
                    ECON_Credit_Booking_New = item.RateID == 89 ? item.OleCommission : 0m,
                    OLE_CORP_Booking_Exis = item.RateID == 90 ? item.OleCommission : 0m,
                    OLE_CORP_Booking_New = item.RateID == 91 ? item.OleCommission : 0m,
                    Project_Local_Exis = item.RateID == 92 ? item.OleCommission : 0m,
                    Project_Local_New = item.RateID == 93 ? item.OleCommission : 0m,
                    Project_Domestic_Exis = item.RateID == 94 ? item.OleCommission : 0m,
                    Project_Domestic_New = item.RateID == 95 ? item.OleCommission : 0m
                });
            }
        }

        private static List<OLEEmpList> AggregateEmployeeCommission(IEnumerable<OLEEmpList> allEmployees)
        {
            return allEmployees
                .GroupBy(employee => new { employee.Emp_no, employee.Cour_id })
                .Select(group =>
                {
                    var first = group.First();
                    return new OLEEmpList
                    {
                        Emp_no = group.Key.Emp_no,
                        Cour_id = group.Key.Cour_id,
                        IsEligible = first.IsEligible,
                        WD = first.WD,
                        CodeType = first.CodeType,
                        CommissionId = first.CommissionId,
                        LocationId = first.LocationId,
                        OLEDispatchProperAmount = group.Sum(item => item.OLEDispatchProperAmount),
                        OLETransitDispatchAmount = group.Sum(item => item.OLETransitDispatchAmount),
                        OLEDeliveryOPSAmount = group.Sum(item => item.OLEDeliveryOPSAmount),
                        OLE_Delivery = group.Sum(item => item.OLE_Delivery),
                        OLE_Credit_Booking = group.Sum(item => item.OLE_Credit_Booking),
                        CEB_Upto_2KG = group.Sum(item => item.CEB_Upto_2KG),
                        CEB_Above_2KG = group.Sum(item => item.CEB_Above_2KG),
                        ECON_Credit_Booking = group.Sum(item => item.ECON_Credit_Booking),
                        OLE_CORP_Booking = group.Sum(item => item.OLE_CORP_Booking),
                        CEB_Upto_2KG_Exis = group.Sum(item => item.CEB_Upto_2KG_Exis),
                        CEB_Upto_2KG_New = group.Sum(item => item.CEB_Upto_2KG_New),
                        CEB_Above_2Kg_Exis = group.Sum(item => item.CEB_Above_2Kg_Exis),
                        CEB_Above_2Kg_New = group.Sum(item => item.CEB_Above_2Kg_New),
                        ECON_Credit_Booking_Exis = group.Sum(item => item.ECON_Credit_Booking_Exis),
                        ECON_Credit_Booking_New = group.Sum(item => item.ECON_Credit_Booking_New),
                        OLE_CORP_Booking_Exis = group.Sum(item => item.OLE_CORP_Booking_Exis),
                        OLE_CORP_Booking_New = group.Sum(item => item.OLE_CORP_Booking_New),
                        Project_Local_Exis = group.Sum(item => item.Project_Local_Exis),
                        Project_Local_New = group.Sum(item => item.Project_Local_New),
                        Project_Domestic_Exis = group.Sum(item => item.Project_Domestic_Exis),
                        Project_Domestic_New = group.Sum(item => item.Project_Domestic_New)
                    };
                })
                .ToList();
        }

        private static List<CommissionProcessPreviewEmployee> BuildCommissionPreviewEmployees(
            IEnumerable<OLEEmpList> allEmployees,
            IEnumerable<EmpCommAdjDtl> adjustments)
        {
            return allEmployees
                .GroupBy(employee => employee.Emp_no ?? string.Empty)
                .Select(group =>
                {
                    var rows = group.ToList();
                    var first = rows.FirstOrDefault();
                    return new CommissionProcessPreviewEmployee
                    {
                        EmpNo = group.Key,
                        RouteCode = rows.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Cour_id))?.Cour_id,
                        WorkingDays = first?.WD ?? 0,
                        IsEligible = first?.IsEligible ?? false,
                        TotalCommission = rows.Sum(CalculateCommissionTotal),
                        AdjustmentAmount = adjustments
                            .Where(adjustment => string.Equals(adjustment.Emp_No, group.Key, StringComparison.OrdinalIgnoreCase))
                            .Sum(adjustment => adjustment.Amount)
                    };
                })
                .OrderBy(employee => employee.EmpNo)
                .ToList();
        }

        private static void MergeCashRowsIntoEmployees(List<OLEEmpList> allEmployees, DataTable cashRows)
        {
            foreach (DataRow cashRow in cashRows.Rows)
            {
                var empNo = GetRowString(cashRow, "emp_no");
                var courId = GetRowString(cashRow, "Cour_id");
                var employees = allEmployees
                    .Where(employee => string.Equals(employee.Emp_no, empNo, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (employees.Any())
                {
                    foreach (var employee in employees)
                    {
                        if (string.Equals(employee.Cour_id, courId, StringComparison.OrdinalIgnoreCase))
                        {
                            ApplyCashCommissionRow(employee, cashRow);
                        }
                    }
                }
                else
                {
                    var employee = new OLEEmpList
                    {
                        Emp_no = empNo,
                        Cour_id = courId
                    };

                    ApplyCashCommissionRow(employee, cashRow);
                    allEmployees.Add(employee);
                }
            }
        }

        private static void ApplyCashCommissionRow(OLEEmpList employee, DataRow row)
        {
            employee.Cour_id = GetRowString(row, "Cour_id");
            employee.DOM_CREDIT = GetRowDecimal(row, "DOM_CREDIT");
            employee.LOCAL_CREDIT = GetRowDecimal(row, "LOCAL_CREDIT");
            employee.LOCAL_DLD = GetRowDecimal(row, "LOCAL_DLD");
            employee.INTL_CREDIT = GetRowDecimal(row, "INTL_CREDIT");
            employee.DomesticDlivery = GetRowDecimal(row, "DomesticDelivery");
            employee.COD = GetRowDecimal(row, "COD");
            employee.OVERNIGHT = GetRowDecimal(row, "OVERNIGHT");
            employee.YB1KG = GetRowDecimal(row, "YB1KG");
            employee.YB2KG = GetRowDecimal(row, "YB2KG");
            employee.YB5KG = GetRowDecimal(row, "YB5KG");
            employee.YB10KG = GetRowDecimal(row, "YB10KG");
            employee.YB15KG = GetRowDecimal(row, "YB15KG");
            employee.YB25KG = GetRowDecimal(row, "YB25KG");
            employee.FLAYER = GetRowDecimal(row, "FLAYER");
            employee.DETAIN = GetRowDecimal(row, "DETAIN");
            employee.OVERLAND = GetRowDecimal(row, "OVERLAND");
            employee.PREPAID = GetRowDecimal(row, "PREPAID");
            employee.LOVELINE = GetRowDecimal(row, "LOVELINE");
            employee.INTL_CASH = GetRowDecimal(row, "INTL_CASH");
            employee.MOFA_OTO = GetRowDecimal(row, "MOFA_OTO");
            employee.MOFA_OTD = GetRowDecimal(row, "MOFA_OTD");
            employee.RMS_COD = GetRowDecimal(row, "Rms_Cod_Booking");
            employee.CASH_EXP_BKG_UpTo_2Kg = GetRowDecimal(row, "CASH_EXP_BKG_UpTo_2Kg");
            employee.CASH_EXP_BKG_Above_2Kg = GetRowDecimal(row, "CASH_EXP_BKG_Above_2Kg");
            employee.CASH_Leop_BOX_Above_2Kg = GetRowDecimal(row, "CASH_Leop_BOX_Above_2Kg");
            employee.CASH_Economy_Booking = GetRowDecimal(row, "CASH_Economy_Booking");
            employee.CASH_OLE_Booking = GetRowDecimal(row, "CASH_OLE_Booking");
            employee.RetailDeduction = GetRowDecimal(row, "Retail_Deduction");
            employee.Insurance_Com = GetRowDecimal(row, "Insurance_Com");
            employee.AllInOne = GetRowDecimal(row, "AllInOne");
            employee.DocumnetCare = GetRowDecimal(row, "DocumnetCare");
            employee.MTD = GetRowDecimal(row, "MTD");
            employee.VAS = GetRowDecimal(row, "VAS");
            employee.IntlDox = GetRowDecimal(row, "IntlDox");
            employee.IntlEconomy = GetRowDecimal(row, "IntlEconomy");
            employee.IntlParcel = GetRowDecimal(row, "IntlParcel");
            employee.ONUpto1kg = GetRowDecimal(row, "ONUpto1kg");
            employee.ONAbove1kg = GetRowDecimal(row, "ONAbove1kg");
            employee.ONUpto1kgRetailCOD = GetRowDecimal(row, "ONUpto1kgRetailCOD");
            employee.ONAbove1kgRetailCOD = GetRowDecimal(row, "ONAbove1kgRetailCOD");
            employee.EconomyRetail = GetRowDecimal(row, "EconomyRetail");
            employee.YB1KGRetail = GetRowDecimal(row, "YB1KGRetail");
            employee.YB2KGRetail = GetRowDecimal(row, "YB2KGRetail");
            employee.YB5KGRetail = GetRowDecimal(row, "YB5KGRetail");
            employee.YB10KGRetail = GetRowDecimal(row, "YB10KGRetail");
            employee.YB15KGRetail = GetRowDecimal(row, "YB15KGRetail");
            employee.YB25KGRetail = GetRowDecimal(row, "YB25KGRetail");
            employee.MyCollect = GetRowDecimal(row, "MyCollect");
            employee.Attestation = GetRowDecimal(row, "Attestation");
            employee.Credit_Debit_Card = GetRowDecimal(row, "Credit_Debit_Card");
            employee.ECommerce_Zero_COD = GetRowDecimal(row, "ECommerce_Zero_COD");
            employee.Passport = GetRowDecimal(row, "Passport");
            employee.CNIC_Card = GetRowDecimal(row, "CNIC_Card");
            employee.Return_E_Com = GetRowDecimal(row, "Return_E_Com");
            employee.Pickup_Leopard = GetRowDecimal(row, "Pickup_Leopard");
            employee.COD_Bonus = GetRowDecimal(row, "COD_Bonus");
            employee.COD_Deduction = GetRowDecimal(row, "COD_Deduction");
        }

        private static List<EmpCommAdjDtl> BuildCommissionAdjustments(
            IEnumerable<OLEEmpList> allEmployees,
            int year,
            int month,
            string cityCode,
            string currentUserId)
        {
            var adjustments = new List<EmpCommAdjDtl>();

            foreach (var group in allEmployees.GroupBy(employee => employee.Emp_no))
            {
                var rows = group.ToList();
                var first = rows.FirstOrDefault();
                if (first == null)
                {
                    continue;
                }

                decimal total = rows.Sum(CalculateCommissionTotal);
                decimal rbiTotal = rows.Sum(CalculateRbiTotal);

                if (total > 0m && total < 1500m && first.IsEligible)
                {
                    int workingDays = first.WD;
                    if (workingDays > 0)
                    {
                        decimal fairAmount = 1500m / 25m * workingDays;
                        fairAmount = fairAmount > 1500m ? 1500m : fairAmount;

                        if (fairAmount > total)
                        {
                            adjustments.Add(new EmpCommAdjDtl
                            {
                                Emp_No = group.Key,
                                Amount = fairAmount - total,
                                Year = year,
                                Month = month,
                                CreatedBy = currentUserId,
                                City_Code = cityCode
                            });
                        }
                    }
                }

                if (rbiTotal > 100000m)
                {
                    adjustments.Add(new EmpCommAdjDtl
                    {
                        Emp_No = group.Key,
                        Amount = (rbiTotal - 100000m) * -1m,
                        Year = year,
                        Month = month,
                        CreatedBy = currentUserId,
                        City_Code = cityCode
                    });
                }
            }

            return adjustments;
        }

        private static decimal CalculateCommissionTotal(OLEEmpList employee)
        {
            return employee.DOM_CREDIT + employee.LOCAL_CREDIT + employee.OLE_Credit_Booking + employee.LOCAL_DLD
                 + employee.INTL_CREDIT + employee.DomesticDlivery + employee.COD + employee.OVERNIGHT
                 + employee.YB1KG + employee.YB2KG + employee.YB5KG + employee.YB10KG + employee.YB15KG
                 + employee.YB25KG + employee.FLAYER + employee.DETAIN + employee.OVERLAND + employee.PREPAID
                 + employee.LOVELINE + employee.INTL_CASH + employee.OLEDeliveryOPSAmount + employee.OLEDispatchProperAmount
                 + employee.OLETransitDispatchAmount + employee.OLE_Delivery + employee.MOFA_OTO + employee.MOFA_OTD
                 + employee.RMS_COD + employee.CEB_Upto_2KG + employee.CEB_Above_2KG + employee.ECON_Credit_Booking
                 + employee.OLE_CORP_Booking + employee.AllInOne + employee.DocumnetCare + employee.MTD + employee.VAS
                 + employee.IntlDox + employee.IntlEconomy + employee.IntlParcel + employee.ONUpto1kg + employee.ONAbove1kg
                 + employee.ONUpto1kgRetailCOD + employee.ONAbove1kgRetailCOD + employee.EconomyRetail + employee.YB1KGRetail
                 + employee.YB2KGRetail + employee.YB5KGRetail + employee.YB10KGRetail + employee.YB15KGRetail
                 + employee.YB25KGRetail + employee.MyCollect + employee.Attestation + employee.Insurance_Com
                 + employee.CEB_Upto_2KG_Exis + employee.CEB_Upto_2KG_New + employee.CEB_Above_2Kg_Exis
                 + employee.CEB_Above_2Kg_New + employee.ECON_Credit_Booking_Exis + employee.ECON_Credit_Booking_New
                 + employee.OLE_CORP_Booking_Exis + employee.OLE_CORP_Booking_New + employee.Project_Local_Exis
                 + employee.Project_Local_New + employee.Project_Domestic_Exis + employee.Project_Domestic_New
                 + employee.CASH_EXP_BKG_UpTo_2Kg + employee.CASH_EXP_BKG_Above_2Kg + employee.CASH_Leop_BOX_Above_2Kg
                 + employee.CASH_Economy_Booking + employee.CASH_OLE_Booking + employee.Credit_Debit_Card
                 + employee.ECommerce_Zero_COD + employee.Passport + employee.CNIC_Card + employee.Return_E_Com
                 + employee.Pickup_Leopard + employee.COD_Bonus + employee.COD_Deduction;
        }

        private static decimal CalculateRbiTotal(OLEEmpList employee)
        {
            return employee.DOM_CREDIT + employee.LOCAL_CREDIT + employee.OLE_Credit_Booking
                 + employee.CEB_Upto_2KG + employee.CEB_Above_2KG + employee.ECON_Credit_Booking + employee.OLE_CORP_Booking
                 + employee.CEB_Upto_2KG_Exis + employee.CEB_Upto_2KG_New + employee.CEB_Above_2Kg_Exis
                 + employee.CEB_Above_2Kg_New + employee.ECON_Credit_Booking_Exis + employee.ECON_Credit_Booking_New
                 + employee.OLE_CORP_Booking_Exis + employee.OLE_CORP_Booking_New + employee.Project_Local_Exis
                 + employee.Project_Local_New + employee.Project_Domestic_Exis + employee.Project_Domestic_New;
        }

        private static async Task InsertCommissionRowsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            List<OLEEmpList> allEmployees,
            int year,
            int month,
            string cityCode,
            string currentUserId)
        {
            if (allEmployees.Count == 0)
            {
                return;
            }

            const string query = @"
                INSERT INTO hr_commissionprocess
                (
                    Year, Month, citycode, Cour_id, emp_no, DOM_CREDIT, LOCAL_CREDIT, LOCAL_DLD, DomesticDelivery, INTL_CREDIT,
                    `OLE_Dispatch_Proper`, `OLE_Transit_Dispatch`, `OLE_Delivery_OPS`, OLE_Credit_Booking, OLE_Delivery, COD, OVERNIGHT, YB1KG, YB2KG, YB5KG, YB10KG, YB15KG, YB25KG, FLAYER,
                    DETAIN, OVERLAND, PREPAID, LOVELINE, INTL_CASH, MOFA_OTO, MOFA_OTD, Rms_Cod_Booking, CEB_UpTo_2Kg, CEB_Above_2Kg, Cor_Economy_Booking, Cor_Ole_Booking, AllInOne, DocumnetCare, MTD, VAS, IntlDox, IntlEconomy, IntlParcel, ONUpto1kg, ONAbove1kg, ONUpto1kgRetailCOD, ONAbove1kgRetailCOD, EconomyRetail, YB1KGRetail, YB2KGRetail, YB5KGRetail, YB10KGRetail, YB15KGRetail, YB25KGRetail, MyCollect, Attestation,
                    CEB_Upto_2KG_Exis, CEB_Upto_2KG_New, CEB_Above_2Kg_Exis, CEB_Above_2Kg_New, ECON_Credit_Booking_Exis, ECON_Credit_Booking_New, OLE_CORP_Booking_Exis, OLE_CORP_Booking_New, Project_Local_Exis, Project_Local_New, Project_Domestic_Exis, Project_Domestic_New,
                    CASH_EXP_BKG_UpTo_2Kg, CASH_EXP_BKG_Above_2Kg, CASH_Leop_BOX_Above_2Kg, CASH_Economy_Booking, CASH_OLE_Booking, Insurance_Com, Retail_Deduction,
                    Credit_Debit_Card, ECommerce_Zero_COD, Passport, CNIC_Card, Return_E_Com, Pickup_Leopard, COD_Bonus, COD_Deduction,
                    `CreatedBy`, CreatedDate
                )
                VALUES
                (
                    @Year, @Month, @CityCode, @Cour_id, @Emp_no, @DOM_CREDIT, @LOCAL_CREDIT, @LOCAL_DLD, @DomesticDelivery, @INTL_CREDIT,
                    @OLE_Dispatch_Proper, @OLE_Transit_Dispatch, @OLE_Delivery_OPS, @OLE_Credit_Booking, @OLE_Delivery, @COD, @OVERNIGHT, @YB1KG, @YB2KG, @YB5KG, @YB10KG, @YB15KG, @YB25KG, @FLAYER,
                    @DETAIN, @OVERLAND, @PREPAID, @LOVELINE, @INTL_CASH, @MOFA_OTO, @MOFA_OTD, @Rms_Cod_Booking, @CEB_UpTo_2Kg, @CEB_Above_2Kg, @Cor_Economy_Booking, @Cor_Ole_Booking, @AllInOne, @DocumnetCare, @MTD, @VAS, @IntlDox, @IntlEconomy, @IntlParcel, @ONUpto1kg, @ONAbove1kg, @ONUpto1kgRetailCOD, @ONAbove1kgRetailCOD, @EconomyRetail, @YB1KGRetail, @YB2KGRetail, @YB5KGRetail, @YB10KGRetail, @YB15KGRetail, @YB25KGRetail, @MyCollect, @Attestation,
                    @CEB_Upto_2KG_Exis, @CEB_Upto_2KG_New, @CEB_Above_2Kg_Exis, @CEB_Above_2Kg_New, @ECON_Credit_Booking_Exis, @ECON_Credit_Booking_New, @OLE_CORP_Booking_Exis, @OLE_CORP_Booking_New, @Project_Local_Exis, @Project_Local_New, @Project_Domestic_Exis, @Project_Domestic_New,
                    @CASH_EXP_BKG_UpTo_2Kg, @CASH_EXP_BKG_Above_2Kg, @CASH_Leop_BOX_Above_2Kg, @CASH_Economy_Booking, @CASH_OLE_Booking, @Insurance_Com, @Retail_Deduction,
                    @Credit_Debit_Card, @ECommerce_Zero_COD, @Passport, @CNIC_Card, @Return_E_Com, @Pickup_Leopard, @COD_Bonus, @COD_Deduction,
                    @CreatedBy, @CreatedDate
                );";

            await connection.ExecuteAsync(query, allEmployees.Select(employee => new
            {
                Year = year,
                Month = month,
                CityCode = cityCode,
                employee.Cour_id,
                Emp_no = employee.Emp_no,
                employee.DOM_CREDIT,
                employee.LOCAL_CREDIT,
                employee.LOCAL_DLD,
                DomesticDelivery = employee.DomesticDlivery,
                employee.INTL_CREDIT,
                OLE_Dispatch_Proper = employee.OLEDispatchProperAmount,
                OLE_Transit_Dispatch = employee.OLETransitDispatchAmount,
                OLE_Delivery_OPS = employee.OLEDeliveryOPSAmount,
                employee.OLE_Credit_Booking,
                OLE_Delivery = employee.OLE_Delivery,
                employee.COD,
                employee.OVERNIGHT,
                employee.YB1KG,
                employee.YB2KG,
                employee.YB5KG,
                employee.YB10KG,
                employee.YB15KG,
                employee.YB25KG,
                employee.FLAYER,
                employee.DETAIN,
                employee.OVERLAND,
                employee.PREPAID,
                employee.LOVELINE,
                employee.INTL_CASH,
                employee.MOFA_OTO,
                employee.MOFA_OTD,
                Rms_Cod_Booking = employee.RMS_COD,
                CEB_UpTo_2Kg = employee.CEB_Upto_2KG,
                CEB_Above_2Kg = employee.CEB_Above_2KG,
                Cor_Economy_Booking = employee.ECON_Credit_Booking,
                Cor_Ole_Booking = employee.OLE_CORP_Booking,
                employee.AllInOne,
                employee.DocumnetCare,
                employee.MTD,
                employee.VAS,
                employee.IntlDox,
                employee.IntlEconomy,
                employee.IntlParcel,
                employee.ONUpto1kg,
                employee.ONAbove1kg,
                employee.ONUpto1kgRetailCOD,
                employee.ONAbove1kgRetailCOD,
                employee.EconomyRetail,
                employee.YB1KGRetail,
                employee.YB2KGRetail,
                employee.YB5KGRetail,
                employee.YB10KGRetail,
                employee.YB15KGRetail,
                employee.YB25KGRetail,
                employee.MyCollect,
                employee.Attestation,
                employee.CEB_Upto_2KG_Exis,
                employee.CEB_Upto_2KG_New,
                employee.CEB_Above_2Kg_Exis,
                employee.CEB_Above_2Kg_New,
                employee.ECON_Credit_Booking_Exis,
                employee.ECON_Credit_Booking_New,
                employee.OLE_CORP_Booking_Exis,
                employee.OLE_CORP_Booking_New,
                employee.Project_Local_Exis,
                employee.Project_Local_New,
                employee.Project_Domestic_Exis,
                employee.Project_Domestic_New,
                employee.CASH_EXP_BKG_UpTo_2Kg,
                employee.CASH_EXP_BKG_Above_2Kg,
                employee.CASH_Leop_BOX_Above_2Kg,
                employee.CASH_Economy_Booking,
                employee.CASH_OLE_Booking,
                employee.Insurance_Com,
                Retail_Deduction = employee.RetailDeduction,
                employee.Credit_Debit_Card,
                employee.ECommerce_Zero_COD,
                employee.Passport,
                employee.CNIC_Card,
                employee.Return_E_Com,
                employee.Pickup_Leopard,
                employee.COD_Bonus,
                employee.COD_Deduction,
                CreatedBy = currentUserId,
                CreatedDate = DateTime.Now
            }), transaction);
        }

        private static async Task ReplaceCommissionAdjustmentsAsync(
            MySqlConnection connection,
            MySqlTransaction transaction,
            List<EmpCommAdjDtl> adjustments,
            int year,
            int month,
            string cityCode)
        {
            await connection.ExecuteAsync(
                @"DELETE FROM `lcs_hr`.`hr_empcommadjdtl`
                  WHERE `Year` = @Year
                    AND `Month` = @Month
                    AND `City_Code` = @CityCode
                    AND Adjusment_Type_id NOT IN (1, 2);",
                new { Year = year, Month = month, CityCode = cityCode },
                transaction);

            if (adjustments.Count == 0)
            {
                return;
            }

            await connection.ExecuteAsync(
                @"INSERT INTO `lcs_hr`.`hr_empcommadjdtl`
                  (`Year`, `Month`, `Emp_No`, `Amount`, `CreatedBy`, `City_Code`)
                  VALUES
                  (@Year, @Month, @Emp_No, @Amount, @CreatedBy, @City_Code);",
                adjustments,
                transaction);
        }

        private static decimal FirstCommissionValue(DataTable table, string routeCode, int columnIndex)
        {
            var row = FindCommissionRows(table, routeCode).FirstOrDefault();
            return row == null ? 0m : DecimalValue(row, columnIndex);
        }

        private static decimal SumCommissionValue(DataTable table, string routeCode, string columnName)
        {
            return FindCommissionRows(table, routeCode).Sum(row => DecimalValue(row, columnName));
        }

        private static IEnumerable<DataRow> FindCommissionRows(DataTable table, string routeCode)
        {
            return table.AsEnumerable().Where(row =>
                string.Equals(
                    Convert.ToString(row["cour_id"], CultureInfo.InvariantCulture)?.Trim(),
                    routeCode.Trim(),
                    StringComparison.OrdinalIgnoreCase));
        }

        private static decimal DecimalValue(DataRow row, string columnName)
        {
            return row.Table.Columns.Contains(columnName) ? DecimalValue(row, row.Table.Columns[columnName].Ordinal) : 0m;
        }

        private static decimal DecimalValue(DataRow row, int columnIndex)
        {
            if (columnIndex < 0 || columnIndex >= row.ItemArray.Length)
            {
                return 0m;
            }

            return row[columnIndex] == DBNull.Value ? 0m : Convert.ToDecimal(row[columnIndex], CultureInfo.InvariantCulture);
        }

        private static void AppendCommissionSourceQueriesCore(StringBuilder query, CommissionProcessContext context)
        {
            query.Append("SELECT `GlLocationId`, CourierID AS cour_id, OleCommission FROM `hr_olecommissionprocess` WHERE RateID = 6 AND YEAR = " + context.Year + " AND MONTH = " + context.Month + " AND `GlLocationId` IN (" + context.LocationIdsCsv + "); ");
            query.Append("SELECT `GlLocationId`, CourierID AS cour_id, OleCommission FROM `hr_olecommissionprocess` WHERE RateID = 7 AND YEAR = " + context.Year + " AND MONTH = " + context.Month + " AND `GlLocationId` IN (" + context.LocationIdsCsv + "); ");
            query.Append("SELECT `GlLocationId`, CourierID AS cour_id, OleCommission FROM `hr_olecommissionprocess` WHERE RateID = 8 AND YEAR = " + context.Year + " AND MONTH = " + context.Month + " AND `GlLocationId` IN (" + context.LocationIdsCsv + "); ");
            query.Append("SELECT 1; ");
            query.Append("SELECT Cour_id AS cour_id, City, Commission FROM hr_codcommission WHERE YEAR=@year AND MONTH=@month and city=@city; ");
            query.Append("SELECT hcc.cour_id, IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN (17,9,40,41) GROUP BY hcc.cour_id, Zone,Service ;");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 1001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN ('21','65','68','71') AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 2001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN ('22','66','69','72') AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 5001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN ('23','52','67','70','73') AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 10001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = '24' AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 25001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN ('25','53') AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN ('10', '20', '61') AND hcc.vendor_id = 0 GROUP BY hcc.cour_id, Zone, Service ; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 5001, 'KG', 'ADDKG') AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN (2,33,42,55,56,57,58,59,60) AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone,Service;");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 10001, 'KG', 'ADDKG') AS Service,hcc.Overland_Zone zone,SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(3, 8) GROUP BY hcc.cour_id, Zone, Service ; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 251, '250GM', '500GM') AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local','Outstation') AS Zone,SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = '26' GROUP BY hcc.cour_id, Zone, Service ; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,SUM(hcc.Gross_Amount) amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = '4' GROUP BY hcc.cour_id; ");
            query.Append("SELECT hcc.cour_id,IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service,hcc.cn_number as cn_numbers,hcc.Gross_Amount AS amount,hcc.InsuranceCommission AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN (6,7,34,47); ");
            query.Append("SELECT `GlLocationId`, CourierID AS cour_id,OleCommission FROM `hr_olecommissionprocess` WHERE RateID in (11) AND YEAR = " + context.Year + " AND MONTH = " + context.Month + " AND `GlLocationId` IN (" + context.LocationIdsCsv + ");");
            query.Append("SELECT `GlLocationId`, CourierID AS cour_id,OleCommission FROM `hr_olecommissionprocess` WHERE RateID in (12) AND YEAR = " + context.Year + " AND MONTH = " + context.Month + " AND `GlLocationId` IN (" + context.LocationIdsCsv + ");");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'MOFA OFFICE TO OFFICE' AS Service,IF(hcc.Station_id = hcc.dest_City_id,'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 27 AND hcc.vendor_id = 0 GROUP BY hcc.cour_id, Zone ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'MOFA OFFICE TO DOORSTEP' AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com,SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 28 AND hcc.vendor_id = 0 GROUP BY hcc.cour_id, Zone ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 15001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 32 AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append("SELECT hcc.cour_id,IF(hcc.Weight < 5001, 'KG', 'ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id,'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) amount, SUM(hcc.InsuranceCommission) AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 99 GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,(CASE WHEN(hcc.Shipment_id IN(20, 17, 18, 19, 9, 40, 41) AND(hcc.weight / 1000) <= 2) THEN 79 WHEN(hcc.Shipment_id IN(20, 17, 18, 19, 9, 40, 41) AND(hcc.weight / 1000) > 2) THEN 80 ELSE 0 END) AS RateID,SUM(hcc.Gross_Amount) amount,SUM(hcc.InsuranceCommission) AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(20,17,18,19,9,40,41) GROUP BY hcc.cour_id, RateID; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id, 81 AS RateID,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN (23,24,25,32) GROUP BY hcc.cour_id, RateID ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id, 82 AS RateID,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN (2,33,39,42,43) GROUP BY hcc.cour_id, RateID ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id, 83 AS RateID,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN (3,8,38) GROUP BY hcc.cour_id, RateID ;");
        }

        private static void AppendCommissionSourceQueriesExtension(StringBuilder query, CommissionProcessContext context)
        {
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'ALL IN ONE' AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com,SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 48 GROUP BY hcc.cour_id, Zone ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'DOCUMENT CARE' AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com,SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 49 GROUP BY hcc.cour_id, Zone ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'MTD' AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.MTDCommission) AS MTD_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate GROUP BY hcc.cour_id, Zone ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'VAS' AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.VASCommission) AS Vas_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate GROUP BY hcc.cour_id, Zone;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service,hcc.cn_number AS cn_numbers,hcc.Gross_Amount AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com,SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(7,31,34,62) GROUP BY hcc.cour_id;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service,hcc.cn_number AS cn_numbers,hcc.Gross_Amount AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com,SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(47) GROUP BY hcc.cour_id;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service,hcc.cn_number AS cn_numbers,hcc.Gross_Amount AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com,SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(6,30,63,64) GROUP BY hcc.cour_id;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id, IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(1, 9, 17) AND hcc.weight_type = 'Dox' AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone, Service ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id, IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(1, 9, 17) AND hcc.weight_type = 'Non Dox' AND hcc.Billing_Type = 'Cash' GROUP BY hcc.cour_id, Zone, Service ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id, IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(1, 9, 17) AND hcc.weight_type = 'Dox' AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone, Service ; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id, IF(hcc.Weight < 501, '500GM', IF(hcc.Weight > 500 AND hcc.Weight < 1001, '1KG', 'ADDKG')) AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN(1, 9, 17) AND hcc.weight_type = 'Non Dox' AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone, Service ; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 5001, 'KG', 'ADDKG') AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN (2,33,42,55,56,57,58,59,60) AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone,Service;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 15001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 21 AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 15001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 22 AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 15001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN ('23','52') AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 15001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 24 AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 15001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 32 AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 15001, 'KG','ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id IN ('25','53') AND hcc.Billing_Type = 'Retail COD' GROUP BY hcc.cour_id, Zone,Service; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,IF(hcc.Weight < 5001, 'KG', 'ADDKG') AS Service,IF(hcc.Station_id = hcc.dest_City_id,'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = " + context.StationId + " AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.Shipment_id = 999 GROUP BY hcc.cour_id, Zone,Service;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'ATTESTATION' AS Service,IF(hcc.Station_id = hcc.dest_City_id,'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone','Other Zone')) AS Zone,SUM(hcc.Gross_Amount) AS amount,SUM(hcc.InsuranceCommission) AS Ins_Com, SUM(hcc.BaseCommission) AS Base_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id=@stationid AND hcc.billing_date BETWEEN @todate AND @fromdate AND hcc.vendor_id <> 0 GROUP BY hcc.cour_id, Zone ;");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'Insurance' AS Service, IF(hcc.Station_id = hcc.dest_City_id, 'Local', IF(hcc.Overnight_Zone = @Overnight_Zone, 'Same Zone', 'Other Zone')) AS Zone, SUM(hcc.Gross_Amount) AS amount, SUM(hcc.InsuranceCommission) AS Ins_Com FROM hr_cash_consignments hcc WHERE hcc.Station_id = @stationid AND hcc.billing_date BETWEEN @todate AND @fromdate GROUP BY hcc.cour_id, Zone;");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,hcc.Shipment_type AS Service,hcc.IncentiveRate AS Rate,COUNT(hcc.cour_id) AS Total_Entries,SUM(hcc.Final_Incentive) AS Base_Com FROM hr_vas_incentive_detail hcc WHERE hcc.Station_id = " + context.StationId + " AND hcc.Delivery_Date BETWEEN @todate AND @fromdate AND hcc.RateID = 97 GROUP BY hcc.cour_id, Service, Rate;");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,hcc.Shipment_type AS Service,hcc.IncentiveRate AS Rate,COUNT(hcc.cour_id) AS Total_Entries,SUM(hcc.Final_Incentive) AS Base_Com FROM hr_vas_incentive_detail hcc WHERE hcc.Station_id = " + context.StationId + " AND hcc.Delivery_Date BETWEEN @todate AND @fromdate AND hcc.RateID = 98 GROUP BY hcc.cour_id, Service, Rate; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,hcc.Shipment_type AS Service,hcc.IncentiveRate AS Rate,COUNT(hcc.cour_id) AS Total_Entries,SUM(hcc.Final_Incentive) AS Base_Com FROM hr_vas_incentive_detail hcc WHERE hcc.Station_id = " + context.StationId + " AND hcc.Delivery_Date BETWEEN @todate AND @fromdate AND hcc.RateID = 96 GROUP BY hcc.cour_id, Service, Rate; ");
            query.Append("SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,hcc.Shipment_type AS Service,hcc.IncentiveRate AS Rate,COUNT(hcc.cour_id) AS Total_Entries,SUM(hcc.Final_Incentive) AS Base_Com FROM hr_vas_incentive_detail hcc WHERE hcc.Station_id = " + context.StationId + " AND hcc.Delivery_Date BETWEEN @todate AND @fromdate AND hcc.RateID = 99 GROUP BY hcc.cour_id, Service, Rate; ");
            query.Append("SELECT `GlLocationId`, CourierID AS cour_id,OleCommission FROM `hr_codreturncommissionprocess` WHERE RateID IN (100,101,102,103) AND YEAR = " + context.Year + " AND MONTH = " + context.Month + " AND `GlLocationId` IN (" + context.LocationIdsCsv + "); ");
            query.Append(@"SELECT LPAD(hcc.cour_id, 5, '0') AS cour_id,'Pickup_Leopard' AS Service,SUM(hcc.Pickup_Leopard) AS Base_Com FROM lcs_hr.asif_data_sept_oct hcc WHERE hcc.origin_city_id = @stationid AND hcc.RC_date BETWEEN @todate AND @fromdate GROUP BY hcc.cour_id;");
            query.Append("SELECT a.Cour_id AS cour_id,'COD_Bonus' AS Service,a.CODBonus AS Base_Com FROM hr_codcommission a WHERE a.year = @year AND a.month = @month and city=@city;");
            query.Append("SELECT a.Cour_id AS cour_id,'COD_Deduction' AS Service,a.CODDeduction AS Base_Com FROM hr_codcommission a WHERE a.year = @year AND a.month = @month and city=@city ;");
        }

        private static async Task<CommissionProcessBaseline> CaptureCommissionPreviewBaselineAsync(
            MySqlConnection connection,
            int year,
            int month,
            string cityCode)
        {
            return await connection.QuerySingleAsync<CommissionProcessBaseline>(
                @"SELECT
                      (
                          SELECT COUNT(*)
                          FROM hr_commissionprocess
                          WHERE Year = @Year
                            AND Month = @Month
                            AND citycode = @CityCode
                      ) AS CommissionRowCount,
                      (
                          SELECT COUNT(*)
                          FROM lcs_hr.hr_empcommadjdtl
                          WHERE Year = @Year
                            AND Month = @Month
                            AND City_Code = @CityCode
                            AND Adjusment_Type_id NOT IN (1, 2)
                      ) AS AdjustmentRowCount,
                      (
                          SELECT COALESCE(SUM(Amount), 0)
                          FROM lcs_hr.hr_empcommadjdtl
                          WHERE Year = @Year
                            AND Month = @Month
                            AND City_Code = @CityCode
                            AND Adjusment_Type_id NOT IN (1, 2)
                      ) AS AdjustmentAmountTotal",
                new { Year = year, Month = month, CityCode = cityCode });
        }

        private static async Task<bool> VerifyCommissionPreviewBaselineAsync(
            MySqlConnection connection,
            int year,
            int month,
            string cityCode,
            CommissionProcessBaseline baseline)
        {
            var current = await CaptureCommissionPreviewBaselineAsync(connection, year, month, cityCode);
            return baseline.CommissionRowCount == current.CommissionRowCount
                && baseline.AdjustmentRowCount == current.AdjustmentRowCount
                && baseline.AdjustmentAmountTotal == current.AdjustmentAmountTotal;
        }

        private static (DateTime fromDate, DateTime toDate) GetCommissionPeriod(int year, int month)
        {
            var startDate = new DateTime(year, month, CommissionStartDay).AddMonths(CommissionStartDiff);
            var endDate = new DateTime(year, month, CommissionEndDay);
            return (startDate, endDate);
        }

        private static string GetRowString(DataRow row, string columnName)
        {
            return !row.Table.Columns.Contains(columnName) || row[columnName] == DBNull.Value
                ? string.Empty
                : Convert.ToString(row[columnName], CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static decimal GetRowDecimal(DataRow row, string columnName)
        {
            if (!row.Table.Columns.Contains(columnName) || row[columnName] == DBNull.Value)
            {
                return 0m;
            }

            return Convert.ToDecimal(row[columnName], CultureInfo.InvariantCulture);
        }

        private sealed class CommissionProcessContext
        {
            public int Year { get; set; }
            public int Month { get; set; }
            public string CityCode { get; set; } = string.Empty;
            public DateTime SalaryDate { get; set; }
            public string StationId { get; set; } = string.Empty;
            public string LocationIdsCsv { get; set; } = string.Empty;
            public string OverlandZone { get; set; } = string.Empty;
            public string OvernightZone { get; set; } = string.Empty;
            public DataTable EmployeeRoutes { get; set; } = new();
        }

        private sealed class CommissionProcessBaseline
        {
            public int CommissionRowCount { get; set; }
            public int AdjustmentRowCount { get; set; }
            public decimal AdjustmentAmountTotal { get; set; }
        }

        private sealed class OLECommission
        {
            public int GlLocationId { get; set; }
            public decimal OleCommission { get; set; }
            public int RateID { get; set; }
            public string? CourierID { get; set; }
            public string? Emp_No { get; set; }
        }

        private sealed class EmpCommAdjDtl
        {
            public int Year { get; set; }
            public int Month { get; set; }
            public string? Emp_No { get; set; }
            public decimal Amount { get; set; }
            public string CreatedBy { get; set; } = string.Empty;
            public string City_Code { get; set; } = string.Empty;
        }

        private sealed class OLEEmpList
        {
            public int LocationId { get; set; }
            public string? Emp_no { get; set; }
            public int WD { get; set; }
            public bool IsEligible { get; set; }
            public string? Cour_id { get; set; }
            public int CodeType { get; set; }
            public int CommissionId { get; set; }
            public decimal OLEDispatchProperAmount { get; set; }
            public decimal OLETransitDispatchAmount { get; set; }
            public decimal OLEDeliveryOPSAmount { get; set; }
            public decimal DOM_CREDIT { get; set; }
            public decimal LOCAL_CREDIT { get; set; }
            public decimal LOCAL_DLD { get; set; }
            public decimal DomesticDlivery { get; set; }
            public decimal INTL_CREDIT { get; set; }
            public decimal COD { get; set; }
            public decimal OVERNIGHT { get; set; }
            public decimal YB1KG { get; set; }
            public decimal YB2KG { get; set; }
            public decimal YB5KG { get; set; }
            public decimal YB10KG { get; set; }
            public decimal YB15KG { get; set; }
            public decimal YB25KG { get; set; }
            public decimal FLAYER { get; set; }
            public decimal DETAIN { get; set; }
            public decimal OVERLAND { get; set; }
            public decimal PREPAID { get; set; }
            public decimal LOVELINE { get; set; }
            public decimal INTL_CASH { get; set; }
            public decimal MOFA_OTO { get; set; }
            public decimal MOFA_OTD { get; set; }
            public decimal RMS_COD { get; set; }
            public decimal OLE_Credit_Booking { get; set; }
            public decimal OLE_Delivery { get; set; }
            public decimal CEB_Upto_2KG { get; set; }
            public decimal CEB_Above_2KG { get; set; }
            public decimal ECON_Credit_Booking { get; set; }
            public decimal OLE_CORP_Booking { get; set; }
            public decimal CASH_EXP_BKG_UpTo_2Kg { get; set; }
            public decimal CASH_EXP_BKG_Above_2Kg { get; set; }
            public decimal CASH_Leop_BOX_Above_2Kg { get; set; }
            public decimal CASH_Economy_Booking { get; set; }
            public decimal CASH_OLE_Booking { get; set; }
            public decimal RetailDeduction { get; set; }
            public decimal Insurance_Com { get; set; }
            public decimal CEB_Upto_2KG_Exis { get; set; }
            public decimal CEB_Upto_2KG_New { get; set; }
            public decimal CEB_Above_2Kg_Exis { get; set; }
            public decimal CEB_Above_2Kg_New { get; set; }
            public decimal ECON_Credit_Booking_Exis { get; set; }
            public decimal ECON_Credit_Booking_New { get; set; }
            public decimal OLE_CORP_Booking_Exis { get; set; }
            public decimal OLE_CORP_Booking_New { get; set; }
            public decimal Project_Local_Exis { get; set; }
            public decimal Project_Local_New { get; set; }
            public decimal Project_Domestic_Exis { get; set; }
            public decimal Project_Domestic_New { get; set; }
            public decimal AllInOne { get; set; }
            public decimal DocumnetCare { get; set; }
            public decimal MTD { get; set; }
            public decimal VAS { get; set; }
            public decimal IntlDox { get; set; }
            public decimal IntlEconomy { get; set; }
            public decimal IntlParcel { get; set; }
            public decimal ONUpto1kg { get; set; }
            public decimal ONAbove1kg { get; set; }
            public decimal ONUpto1kgRetailCOD { get; set; }
            public decimal ONAbove1kgRetailCOD { get; set; }
            public decimal EconomyRetail { get; set; }
            public decimal YB1KGRetail { get; set; }
            public decimal YB2KGRetail { get; set; }
            public decimal YB5KGRetail { get; set; }
            public decimal YB10KGRetail { get; set; }
            public decimal YB15KGRetail { get; set; }
            public decimal YB25KGRetail { get; set; }
            public decimal MyCollect { get; set; }
            public decimal Attestation { get; set; }
            public decimal Credit_Debit_Card { get; set; }
            public decimal ECommerce_Zero_COD { get; set; }
            public decimal Passport { get; set; }
            public decimal CNIC_Card { get; set; }
            public decimal Return_E_Com { get; set; }
            public decimal Pickup_Leopard { get; set; }
            public decimal COD_Bonus { get; set; }
            public decimal COD_Deduction { get; set; }
        }
    }
}
