using System.Globalization;
using System.Text;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Accounts;
using WCTests.Attendance;
using WCTests.Billing;
using WCTests.Infrastructure;
using WCTests.Membership;

namespace WCTests.Reports;

[TestClass]
public sealed class ReportServiceTests : DbTestBase
{
    private static ReportRange Range(DateTime? from = null, DateTime? to = null) =>
        new(from ?? DateTime.Today, to ?? DateTime.Today);

    [TestMethod]
    public void ReportRange_ValidatesInclusiveDatesAndFiveYearLimit()
    {
        var firstDay = new DateTime(2026, 1, 1);
        var sameDay = new ReportRange(firstDay, firstDay);
        var maximum = new ReportRange(firstDay, firstDay.AddDays(ReportRange.MaxDays));
        var tooLong = new ReportRange(firstDay, firstDay.AddDays(ReportRange.MaxDays + 1));
        var reversed = new ReportRange(firstDay.AddDays(1), firstDay);

        Assert.IsNull(sameDay.Validate());
        Assert.AreEqual(firstDay.Date, sameDay.StartLocal);
        Assert.AreEqual(firstDay.Date.AddDays(1), sameDay.EndLocalExclusive);
        Assert.AreEqual(DateTime.SpecifyKind(firstDay.Date, DateTimeKind.Local).ToUniversalTime(), sameDay.StartUtc);
        Assert.AreEqual(DateTime.SpecifyKind(firstDay.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime(), sameDay.EndUtcExclusive);
        var formattedDay = firstDay.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
        Assert.AreEqual($"{formattedDay} to {formattedDay}", sameDay.Label);
        Assert.IsNull(maximum.Validate());
        Assert.AreEqual("Choose a date range of 5 years or less.", tooLong.Validate());
        Assert.AreEqual("The start date must be on or before the end date.", reversed.Validate());
    }

    [TestMethod]
    public void ReportRequest_ToExportUrl_EncodesKindAndOptionalFilters()
    {
        var filtered = new ReportRequest(ReportKind.Membership, new ReportRange(new DateTime(2026, 2, 3), new DateTime(2026, 2, 4)),
            MemberMembershipStatus.Holding, 42);
        var unfiltered = new ReportRequest(ReportKind.Attendance, new ReportRange(new DateTime(2026, 2, 3), new DateTime(2026, 2, 4)));

        Assert.AreEqual("/reports/export/membership?from=2026-02-03&to=2026-02-04&status=Holding&service=42", filtered.ToExportUrl());
        Assert.AreEqual("/reports/export/attendance?from=2026-02-03&to=2026-02-04", unfiltered.ToExportUrl());
    }

    [TestMethod]
    public void ReportCsv_ToBytes_WritesUtf8BomAndEscapesCsvAndSpreadsheetFormulas()
    {
        var negativeAmount = (-12.50m).ToString(CultureInfo.CurrentCulture);
        var report = new ReportData(
            "Monthly, summary",
            "Mar 1, 2026 to Mar 31, 2026",
            new DateTime(2026, 4, 1, 13, 5, 0),
            new[] { "Status: Active", "Search: \"A\"" },
            new[] { new ReportSummaryItem("Revenue", "=SUM(1,2)"), new ReportSummaryItem("Refund", negativeAmount) },
            new[]
            {
                new ReportTable("Transactions", new[] { "Description", "Value" }, new IReadOnlyList<string>[]
                {
                    new[] { "line one\nline two", "+1" },
                    new[] { "He said \"yes\"", "@SUM(A1:A2)" },
                    new[] { "-text", "\tcmd" },
                    new[] { "\rline", negativeAmount },
                    new[] { "normal", negativeAmount }
                })
            });

        var bytes = ReportCsv.ToBytes(report);
        var text = new UTF8Encoding(false).GetString(bytes, Encoding.UTF8.GetPreamble().Length,
            bytes.Length - Encoding.UTF8.GetPreamble().Length);

        CollectionAssert.AreEqual(Encoding.UTF8.GetPreamble(), bytes.Take(Encoding.UTF8.GetPreamble().Length).ToArray());
        StringAssert.Contains(text, "\"Monthly, summary\"\r\n");
        StringAssert.Contains(text, "Filter,\"Search: \"\"A\"\"\"\r\n");
        StringAssert.Contains(text, "Generated,2026-04-01 1:05 PM\r\n");
        StringAssert.Contains(text, "Revenue,\"'=SUM(1,2)\"\r\n");
        StringAssert.Contains(text, $"Refund,{negativeAmount}\r\n");
        StringAssert.Contains(text, "\"line one\nline two\",'+1\r\n");
        StringAssert.Contains(text, "\"He said \"\"yes\"\"\",'@SUM(A1:A2)\r\n");
        StringAssert.Contains(text, "'-text,'\tcmd\r\n");
        StringAssert.Contains(text, $"\"'\rline\",{negativeAmount}\r\n");
        StringAssert.Contains(text, $"normal,{negativeAmount}\r\n");
    }

    [TestMethod]
    public async Task BuildAsync_RejectsNonManagersAndInvalidRanges()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db);
        var manager = await AccountsTestData.AddManagerAsync(db);

        var notManager = await ReportService.BuildAsync(db, member.UserId,
            new ReportRequest(ReportKind.Membership, Range()));
        var unknownUser = await ReportService.BuildAsync(db, int.MaxValue,
            new ReportRequest(ReportKind.Membership, Range()));
        var reversed = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Membership, Range(DateTime.Today.AddDays(1), DateTime.Today)));
        var tooLong = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Membership, Range(DateTime.Today.AddDays(-(ReportRange.MaxDays + 1)), DateTime.Today)));

        Assert.IsTrue(notManager.NotAllowed);
        Assert.IsNull(notManager.Data);
        Assert.AreEqual("Only managers can generate reports.", notManager.Error);
        Assert.IsTrue(unknownUser.NotAllowed);
        Assert.AreEqual(notManager.Error, unknownUser.Error);
        Assert.IsFalse(reversed.NotAllowed);
        Assert.IsNull(reversed.Data);
        Assert.AreEqual("The start date must be on or before the end date.", reversed.Error);
        Assert.IsNull(tooLong.Data);
        Assert.AreEqual("Choose a date range of 5 years or less.", tooLong.Error);
    }

    [TestMethod]
    public async Task BuildAsync_MembershipReportSummarizesStatusesPlansRequestsAndVisits()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        var plan = await MembershipTestData.AddPlanAsync(db, "Gold", 50m);
        var started = DateTime.Today;
        var active = await MembershipTestData.AddMemberAsync(db, plan, MemberMembershipStatus.Active, started, name: "Avery Active");
        var holding = await MembershipTestData.AddMemberAsync(db, plan, MemberMembershipStatus.Holding, started, name: "Bea Holding");
        var inactive = await MembershipTestData.AddMemberAsync(db, status: MemberMembershipStatus.Inactive, noContractStart: true, name: "Cal Inactive");
        var noPlan = await MembershipTestData.AddMemberAsync(db, name: "Dee No Plan");
        var range = Range();

        var (_, session) = await MembershipTestData.AddSessionAsync(db, start: started.AddHours(10));
        var second = await MembershipTestData.AddSessionAsync(db, start: started.AddHours(12));
        await AttendanceTestData.AddLogAsync(db, active.UserId, session.SessionId, AttendanceStatus.Present,
            timestamp: AccountsTestData.LocalNoonUtc(started));
        await AttendanceTestData.AddLogAsync(db, active.UserId, second.Session.SessionId, AttendanceStatus.Late,
            timestamp: AccountsTestData.LocalNoonUtc(started.AddDays(-1)));
        await AttendanceTestData.AddLogAsync(db, holding.UserId, session.SessionId, AttendanceStatus.Absent,
            timestamp: AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddReservationAsync(db, session.SessionId, active.UserId, ReservationStatus.Confirmed,
            AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddReservationAsync(db, session.SessionId, holding.UserId, ReservationStatus.Expired,
            AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddReservationAsync(db, session.SessionId, inactive.UserId, ReservationStatus.Waitlisted,
            AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddRequestAsync(db, active.UserId, MembershipRequestType.Hold, MembershipRequestStatus.Pending,
            started, requestedAt: AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddRequestAsync(db, active.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.Approved,
            started, requestedAt: AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddRequestAsync(db, active.UserId, MembershipRequestType.PlanChange, MembershipRequestStatus.Rejected,
            started, requestedAt: AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddRequestAsync(db, holding.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.Completed,
            started, requestedAt: AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddRequestAsync(db, holding.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.InEffect,
            started, requestedAt: AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddRequestAsync(db, holding.UserId, MembershipRequestType.Cancellation, MembershipRequestStatus.Withdrawn,
            started, requestedAt: AccountsTestData.LocalNoonUtc(started));
        await MembershipTestData.AddRequestAsync(db, active.UserId, MembershipRequestType.Hold, MembershipRequestStatus.InEffect,
            started, requestedAt: AccountsTestData.LocalNoonUtc(started));

        var result = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Membership, range, MemberMembershipStatus.Holding));

        Assert.IsNotNull(result.Data);
        Assert.IsNull(result.Error);
        var data = result.Data;
        Assert.AreEqual("Membership Report", data.Title);
        Assert.AreEqual(3, data.Tables.Count);
        Assert.AreEqual("2", AccountsTestData.SummaryValue(data, "Active"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(data, "On hold"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(data, "Inactive"));
        Assert.AreEqual("2", AccountsTestData.SummaryValue(data, "New memberships started in range"));
        Assert.AreEqual("3", AccountsTestData.SummaryValue(data, "Cancellations taking effect in range"));
        Assert.AreEqual("7", AccountsTestData.SummaryValue(data, "Membership requests submitted in range"));
        Assert.AreEqual("2", AccountsTestData.SummaryValue(data, "Facility visits in range (present or late)"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(data, "Members who visited in range"));
        Assert.AreEqual("2", AccountsTestData.SummaryValue(data, "Program reservations in range"));
        Assert.AreEqual("Member list limited to status: On hold", data.Filters.Single());

        var byPlan = AccountsTestData.Table(data, "Members by plan (current snapshot)");
        Assert.AreEqual(2, byPlan.Rows.Count);
        CollectionAssert.AreEqual(new[] { "No plan selected", "n/a", "n/a", "1", "0", "1", "2" },
            byPlan.Rows.Single(r => r[0] == "No plan selected").ToArray());
        var activity = AccountsTestData.Table(data, "Membership requests submitted in range");
        CollectionAssert.AreEqual(new[] { "Cancellation", "4", "3", "0", "0", "1" },
            activity.Rows.Single(r => r[0] == "Cancellation").ToArray());
        CollectionAssert.AreEqual(new[] { "Hold", "2", "1", "1", "0", "0" },
            activity.Rows.Single(r => r[0] == "Hold").ToArray());
        var memberRows = AccountsTestData.Table(data, "Member list").Rows;
        Assert.AreEqual(1, memberRows.Count);
        Assert.AreEqual("Bea Holding", memberRows[0][0]);
        Assert.AreEqual("On hold", memberRows[0][3]);
        Assert.AreEqual("Never", memberRows[0][7]);

        var unfiltered = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Membership, range));
        Assert.IsNotNull(unfiltered.Data);
        Assert.AreEqual(0, unfiltered.Data.Filters.Count);
        var activeRow = AccountsTestData.Table(unfiltered.Data, "Member list").Rows.Single(r => r[0] == "Avery Active");
        Assert.AreEqual("Gold", activeRow[2]);
        Assert.AreEqual("Active", activeRow[3]);
        Assert.AreEqual("2", activeRow[5]);
        Assert.AreEqual("1", activeRow[6]);
        Assert.AreEqual(AccountsTestData.Stamp(AccountsTestData.LocalNoonUtc(started)), activeRow[7]);
    }

    [TestMethod]
    public async Task BuildAsync_FinancialReportSeparatesCollectedRefundedOutstandingAndGuestRevenue()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        var member = await BillingTestData.AddMemberAsync(db, name: "Morgan Member");
        var from = DateTime.Today.AddDays(-2);
        var through = DateTime.Today;
        var inRange = AccountsTestData.LocalNoonUtc(through);
        var beforeRange = AccountsTestData.LocalNoonUtc(from.AddDays(-1));

        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 100m, adjusted: -10m, refunded: 20m,
            timestamp: inRange, description: "Paid membership", status: BillingPaymentStatus.Paid);
        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 60m, adjusted: 5m, timestamp: inRange,
            status: BillingPaymentStatus.Failed, failureReason: "Declined");
        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 30m, timestamp: inRange,
            status: BillingPaymentStatus.Pending);
        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 30m, adjusted: -40m, timestamp: inRange,
            status: BillingPaymentStatus.Pending);
        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 50m, timestamp: beforeRange,
            status: BillingPaymentStatus.Pending);
        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 40m, refunded: 40m, timestamp: inRange,
            status: BillingPaymentStatus.Refunded);
        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 25m, timestamp: inRange,
            status: BillingPaymentStatus.Waived);

        await AttendanceTestData.AddPassAsync(db, visitDate: through, amount: 15m);
        var billedGuest = await AttendanceTestData.AddPassAsync(db, visitDate: through, amount: 9m);
        await BillingTestData.AddRecordAsync(db, member.UserId, amount: 9m, timestamp: inRange,
            type: BillingChargeType.GuestPass, guestPassId: billedGuest.GuestDayPassId);

        var result = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Financial, Range(from, through)));

        Assert.IsNotNull(result.Data);
        var data = result.Data;
        Assert.AreEqual("Financial Report", data.Title);
        Assert.AreEqual("7", AccountsTestData.SummaryValue(data, "Transactions in range"));
        Assert.AreEqual(AccountsTestData.Money(294m), AccountsTestData.SummaryValue(data, "Billed (before adjustments)"));
        Assert.AreEqual(AccountsTestData.Money(-45m), AccountsTestData.SummaryValue(data, "Credits and fees applied"));
        Assert.AreEqual(AccountsTestData.Money(139m), AccountsTestData.SummaryValue(data, "Collected"));
        Assert.AreEqual(AccountsTestData.Money(60m), AccountsTestData.SummaryValue(data, "Refunded"));
        Assert.AreEqual(AccountsTestData.Money(79m), AccountsTestData.SummaryValue(data, "Net revenue"));
        Assert.AreEqual(AccountsTestData.Money(95m), AccountsTestData.SummaryValue(data, "Unpaid from this range"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(data, "Failed payments in range"));
        Assert.AreEqual(AccountsTestData.Money(145m), AccountsTestData.SummaryValue(data, "Total outstanding at end of range"));
        Assert.AreEqual(AccountsTestData.Money(15m), AccountsTestData.SummaryValue(data, "Guest day passes paid (not in transactions)"));
        Assert.AreEqual(1, AccountsTestData.Table(data, "Transactions by payment status").Rows.Count(r => r[0] == "Waived"));
        Assert.AreEqual(1, AccountsTestData.Table(data, "Outstanding balances by member").Rows.Count);
        var transactions = AccountsTestData.Table(data, "Transactions").Rows;
        Assert.AreEqual(7, transactions.Count);
        Assert.IsTrue(transactions.Any(r => r[2] == "Morgan Member" && r[10] == "n/a"));
    }

    [TestMethod]
    public async Task BuildAsync_AttendanceReportSummarizesEnrollmentAndAppliesServiceFilter()
    {
        await using var db = NewContext();
        var manager = await AccountsTestData.AddManagerAsync(db);
        var instructor = await AttendanceTestData.AddInstructorAsync(db);
        var service = await AttendanceTestData.AddServiceAsync(db, "Yoga");
        var otherService = await AttendanceTestData.AddServiceAsync(db, "Swim");
        var start = DateTime.Today.AddDays(-1).AddHours(9);
        var past = await AttendanceTestData.AddSessionAsync(db, service.ServiceId, instructor.UserId, start,
            room: "Studio A", capacity: 10);
        var upcoming = await AttendanceTestData.AddSessionAsync(db, otherService.ServiceId, instructor.UserId,
            DateTime.Today.AddDays(1).AddHours(10), room: "Pool", capacity: 5);
        var present = await AttendanceTestData.AddMemberAsync(db, "Avery Present");
        var late = await AttendanceTestData.AddMemberAsync(db, "Bea Late");
        var absent = await AttendanceTestData.AddMemberAsync(db, "Cal Absent");
        var noShow = await AttendanceTestData.AddMemberAsync(db, "Dee No-show");
        var walkIn = await AttendanceTestData.AddMemberAsync(db, "Eli Walk-in");
        var waiting = await AttendanceTestData.AddMemberAsync(db, "Finn Waitlist");
        var cancelled = await AttendanceTestData.AddMemberAsync(db, "Gray Cancelled");
        var noRecord = await AttendanceTestData.AddMemberAsync(db, "Gail Not Recorded");
        var futureConfirmed = await AttendanceTestData.AddMemberAsync(db, "Hal Upcoming");
        var futureWaiting = await AttendanceTestData.AddMemberAsync(db, "Ian Waiting");

        await AttendanceTestData.AddReservationAsync(db, present.UserId, past.SessionId, ReservationStatus.Confirmed);
        await AttendanceTestData.AddReservationAsync(db, late.UserId, past.SessionId, ReservationStatus.Expired);
        await AttendanceTestData.AddReservationAsync(db, absent.UserId, past.SessionId, ReservationStatus.Confirmed);
        await AttendanceTestData.AddReservationAsync(db, noShow.UserId, past.SessionId, ReservationStatus.Confirmed);
        await AttendanceTestData.AddReservationAsync(db, waiting.UserId, past.SessionId, ReservationStatus.Waitlisted);
        await AttendanceTestData.AddReservationAsync(db, cancelled.UserId, past.SessionId, ReservationStatus.Cancelled);
        await AttendanceTestData.AddReservationAsync(db, noRecord.UserId, past.SessionId, ReservationStatus.Confirmed);
        await AttendanceTestData.AddReservationAsync(db, futureConfirmed.UserId, upcoming.SessionId, ReservationStatus.Confirmed);
        await AttendanceTestData.AddReservationAsync(db, futureWaiting.UserId, upcoming.SessionId, ReservationStatus.Waitlisted);
        await AttendanceTestData.AddLogAsync(db, present.UserId, past.SessionId, AttendanceStatus.Present);
        await AttendanceTestData.AddLogAsync(db, late.UserId, past.SessionId, AttendanceStatus.Late);
        await AttendanceTestData.AddLogAsync(db, absent.UserId, past.SessionId, AttendanceStatus.Absent);
        await AttendanceTestData.AddLogAsync(db, noShow.UserId, past.SessionId, AttendanceStatus.NoShow);
        await AttendanceTestData.AddLogAsync(db, walkIn.UserId, past.SessionId, AttendanceStatus.Present, unregistered: true);

        var requestRange = Range(DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
        var all = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Attendance, requestRange));
        var filtered = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Attendance, requestRange, ServiceId: service.ServiceId));
        var unknownFilter = await ReportService.BuildAsync(db, manager.UserId,
            new ReportRequest(ReportKind.Attendance, requestRange, ServiceId: int.MaxValue));

        Assert.IsNotNull(all.Data);
        Assert.AreEqual("Attendance & Program Report", all.Data.Title);
        Assert.AreEqual("2", AccountsTestData.SummaryValue(all.Data, "Sessions in range"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(all.Data, "Sessions with attendance recorded"));
        Assert.AreEqual("6", AccountsTestData.SummaryValue(all.Data, "Enrolled participants"));
        Assert.AreEqual("2", AccountsTestData.SummaryValue(all.Data, "On waitlists"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(all.Data, "Present"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(all.Data, "Late"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(all.Data, "Absent"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(all.Data, "No-shows"));
        Assert.AreEqual("1", AccountsTestData.SummaryValue(all.Data, "Walk-ins (not registered)"));
        Assert.AreEqual(AccountsTestData.Percent(2m, 4m), AccountsTestData.SummaryValue(all.Data, "Attendance rate (of recorded)"));
        Assert.IsTrue(AccountsTestData.Table(all.Data, "Enrollment").Rows.Any(r => r[3] == "Hal Upcoming" && r[6] == "Upcoming"));
        Assert.IsTrue(AccountsTestData.Table(all.Data, "Enrollment").Rows.Any(r => r[3] == "Ian Waiting" && r[6] == "Upcoming"));
        Assert.IsTrue(AccountsTestData.Table(all.Data, "Enrollment").Rows.Any(r => r[3] == "Finn Waitlist" && r[6] == "Waitlisted"));
        Assert.IsTrue(AccountsTestData.Table(all.Data, "Enrollment").Rows.Any(r => r[3] == "Gail Not Recorded" && r[6] == "Not recorded"));
        Assert.IsTrue(AccountsTestData.Table(all.Data, "Enrollment").Rows.Any(r => r[3] == "Eli Walk-in" && r[4] == "Walk-in"));
        Assert.IsFalse(AccountsTestData.Table(all.Data, "Enrollment").Rows.Any(r => r[3] == "Gray Cancelled"));

        Assert.IsNotNull(filtered.Data);
        Assert.AreEqual("Limited to program: Yoga", filtered.Data.Filters.Single());
        Assert.AreEqual("1", AccountsTestData.SummaryValue(filtered.Data, "Sessions in range"));
        Assert.IsNotNull(unknownFilter.Data);
        Assert.AreEqual("Limited to program: Unknown", unknownFilter.Data.Filters.Single());
        Assert.AreEqual("0", AccountsTestData.SummaryValue(unknownFilter.Data, "Sessions in range"));
        Assert.AreEqual("n/a", AccountsTestData.SummaryValue(unknownFilter.Data, "Capacity used"));
        Assert.AreEqual("n/a", AccountsTestData.SummaryValue(unknownFilter.Data, "Attendance rate (of recorded)"));
    }
}
