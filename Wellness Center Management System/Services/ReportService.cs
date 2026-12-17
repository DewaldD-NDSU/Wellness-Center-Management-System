using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public enum ReportKind
    {
        Membership,
        Financial,
        Attendance
    }

    // Both ends are local calendar dates and both are included.
    public readonly record struct ReportRange(DateTime From, DateTime To)
    {
        public const int MaxDays = 1830;

        public DateTime StartLocal => From.Date;
        public DateTime EndLocalExclusive => To.Date.AddDays(1);

        // Billing timestamps are stored in UTC, so the local day boundaries are converted for those queries.
        public DateTime StartUtc => ToUtc(StartLocal);
        public DateTime EndUtcExclusive => ToUtc(EndLocalExclusive);

        public string Label => $"{From:MMM d, yyyy} to {To:MMM d, yyyy}";

        public string? Validate()
        {
            if (From.Date > To.Date)
            {
                return "The start date must be on or before the end date.";
            }

            return (To.Date - From.Date).TotalDays > MaxDays ? "Choose a date range of 5 years or less." : null;
        }

        private static DateTime ToUtc(DateTime local) => DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
    }

    public sealed record ReportRequest(ReportKind Kind, ReportRange Range, MemberMembershipStatus? Status = null, int? ServiceId = null)
    {
        public string ToExportUrl()
        {
            var inv = CultureInfo.InvariantCulture;
            var url = $"/reports/export/{Kind.ToString().ToLowerInvariant()}?from={Range.From.ToString("yyyy-MM-dd", inv)}&to={Range.To.ToString("yyyy-MM-dd", inv)}";
            if (Status is MemberMembershipStatus status)
            {
                url += $"&status={status}";
            }

            if (ServiceId is int serviceId)
            {
                url += $"&service={serviceId}";
            }

            return url;
        }
    }

    public sealed record ReportSummaryItem(string Label, string Value);

    public sealed record ReportTable(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, string? Note = null);

    // Everything a report shows. The page, the print view and the CSV export all render this one object, so they always agree.
    public sealed record ReportData(
        string Title, string RangeLabel, DateTime GeneratedAt, IReadOnlyList<string> Filters,
        IReadOnlyList<ReportSummaryItem> Summary, IReadOnlyList<ReportTable> Tables);

    public sealed record ReportResult(ReportData? Data, string? Error = null, bool NotAllowed = false);

    // Read-only reports for managers. Every report re-checks that the acting user is a manager on the server.
    public static class ReportService
    {
        public static async Task<ReportResult> BuildAsync(WellnessCenterContext db, int actingUserId, ReportRequest request)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new ReportResult(null, "Only managers can generate reports.", true);
            }

            if (request.Range.Validate() is string problem)
            {
                return new ReportResult(null, problem);
            }

            var data = request.Kind switch
            {
                ReportKind.Membership => await BuildMembershipAsync(db, request),
                ReportKind.Financial => await BuildFinancialAsync(db, request),
                _ => await BuildAttendanceAsync(db, request)
            };

            return new ReportResult(data);
        }

        private static string Money(decimal value) => value.ToString("C", CultureInfo.CurrentCulture);

        private static string Percent(decimal part, decimal whole) => whole <= 0 ? "n/a" : (part / whole).ToString("P0", CultureInfo.CurrentCulture);

        private static string Day(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static string Stamp(DateTime utc) => BillingService.ToLocal(utc).ToString("yyyy-MM-dd h:mm tt", CultureInfo.InvariantCulture);

        private static string StatusLabel(MemberMembershipStatus status) => status == MemberMembershipStatus.Holding ? "On hold" : status.ToString();

        private static ReportSummaryItem Item(string label, string value) => new(label, value);

        private static ReportSummaryItem Item(string label, int value) => new(label, value.ToString("N0", CultureInfo.CurrentCulture));

        // ---- 14.1 Membership ---------------------------------------------------------------------------------

        private static async Task<ReportData> BuildMembershipAsync(WellnessCenterContext db, ReportRequest request)
        {
            var range = request.Range;
            var members = await db.Members.AsNoTracking()
                .Select(m => new { m.UserId, m.Name, m.Email, m.MembershipStatus, m.MembershipPlanId, m.ContractStartDate })
                .ToListAsync();
            var plans = await db.MembershipPlans.AsNoTracking()
                .OrderBy(p => p.TierLevel)
                .Select(p => new { p.PlanId, p.PlanName, p.Price, p.BillingFrequency })
                .ToListAsync();
            var planNames = plans.ToDictionary(p => p.PlanId, p => p.PlanName);

            var visitIds = await (
                from l in db.AttendanceLogs.AsNoTracking()
                join s in db.ProgramSessions.AsNoTracking() on l.SessionId equals s.SessionId
                where s.StartTime >= range.StartLocal && s.StartTime < range.EndLocalExclusive
                    && (l.Status == AttendanceStatus.Present || l.Status == AttendanceStatus.Late)
                select l.ParticipantId
            ).ToListAsync();
            var visits = visitIds.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

            var bookedIds = await (
                from r in db.Reservations.AsNoTracking()
                join s in db.ProgramSessions.AsNoTracking() on r.ProgramSessionId equals s.SessionId
                where s.StartTime >= range.StartLocal && s.StartTime < range.EndLocalExclusive
                    && (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Expired)
                select r.MemberId
            ).ToListAsync();
            var booked = bookedIds.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());

            var lastVisit = await db.AttendanceLogs.AsNoTracking()
                .Where(l => l.Status == AttendanceStatus.Present || l.Status == AttendanceStatus.Late)
                .GroupBy(l => l.ParticipantId)
                .Select(g => new { Id = g.Key, Last = g.Max(l => l.CheckInTimestamp) })
                .ToDictionaryAsync(g => g.Id, g => g.Last);

            var requests = await db.MembershipRequests.AsNoTracking()
                .Where(r => r.RequestedAt >= range.StartUtc && r.RequestedAt < range.EndUtcExclusive)
                .Select(r => new { r.Type, r.Status })
                .ToListAsync();
            var cancellationsEffective = await db.MembershipRequests.AsNoTracking()
                .CountAsync(r => r.Type == MembershipRequestType.Cancellation
                    && r.EffectiveDate >= range.StartLocal && r.EffectiveDate < range.EndLocalExclusive
                    && (r.Status == MembershipRequestStatus.Approved || r.Status == MembershipRequestStatus.InEffect || r.Status == MembershipRequestStatus.Completed));

            var newMembers = members.Count(m => m.ContractStartDate is DateTime start && start >= range.StartLocal && start < range.EndLocalExclusive);

            var summary = new List<ReportSummaryItem>
            {
                Item("Members (right now)", members.Count),
                Item("Active", members.Count(m => m.MembershipStatus == MemberMembershipStatus.Active)),
                Item("On hold", members.Count(m => m.MembershipStatus == MemberMembershipStatus.Holding)),
                Item("Inactive", members.Count(m => m.MembershipStatus == MemberMembershipStatus.Inactive)),
                Item("New memberships started in range", newMembers),
                Item("Cancellations taking effect in range", cancellationsEffective),
                Item("Membership requests submitted in range", requests.Count),
                Item("Facility visits in range (present or late)", visitIds.Count),
                Item("Members who visited in range", visits.Count),
                Item("Program reservations in range", bookedIds.Count)
            };

            var byPlan = new List<string[]>();
            foreach (var plan in plans)
            {
                var inPlan = members.Where(m => m.MembershipPlanId == plan.PlanId).ToList();
                byPlan.Add(new[]
                {
                    plan.PlanName, Money(plan.Price), plan.BillingFrequency.ToString(),
                    inPlan.Count(m => m.MembershipStatus == MemberMembershipStatus.Active).ToString(),
                    inPlan.Count(m => m.MembershipStatus == MemberMembershipStatus.Holding).ToString(),
                    inPlan.Count(m => m.MembershipStatus == MemberMembershipStatus.Inactive).ToString(),
                    inPlan.Count.ToString()
                });
            }

            var noPlan = members.Where(m => m.MembershipPlanId is null || !planNames.ContainsKey(m.MembershipPlanId.Value)).ToList();
            if (noPlan.Count > 0)
            {
                byPlan.Add(new[]
                {
                    "No plan selected", "n/a", "n/a",
                    noPlan.Count(m => m.MembershipStatus == MemberMembershipStatus.Active).ToString(),
                    noPlan.Count(m => m.MembershipStatus == MemberMembershipStatus.Holding).ToString(),
                    noPlan.Count(m => m.MembershipStatus == MemberMembershipStatus.Inactive).ToString(),
                    noPlan.Count.ToString()
                });
            }

            var activity = new List<string[]>();
            foreach (var type in Enum.GetValues<MembershipRequestType>())
            {
                var ofType = requests.Where(r => r.Type == type).ToList();
                activity.Add(new[]
                {
                    type == MembershipRequestType.PlanChange ? "Plan change" : type.ToString(),
                    ofType.Count.ToString(),
                    ofType.Count(r => r.Status is MembershipRequestStatus.Approved or MembershipRequestStatus.InEffect or MembershipRequestStatus.Completed).ToString(),
                    ofType.Count(r => r.Status == MembershipRequestStatus.Pending).ToString(),
                    ofType.Count(r => r.Status == MembershipRequestStatus.Rejected).ToString(),
                    ofType.Count(r => r.Status == MembershipRequestStatus.Withdrawn).ToString()
                });
            }

            var detail = members
                .Where(m => request.Status is null || m.MembershipStatus == request.Status)
                .OrderBy(m => m.Name)
                .Select(m => new[]
                {
                    m.Name, m.Email,
                    m.MembershipPlanId is int planId && planNames.TryGetValue(planId, out var planName) ? planName : "None",
                    StatusLabel(m.MembershipStatus),
                    m.ContractStartDate is DateTime started ? Day(started) : "n/a",
                    visits.GetValueOrDefault(m.UserId).ToString(),
                    booked.GetValueOrDefault(m.UserId).ToString(),
                    lastVisit.TryGetValue(m.UserId, out var last) ? Stamp(last) : "Never"
                })
                .ToList();

            var filters = new List<string>();
            if (request.Status is MemberMembershipStatus status)
            {
                filters.Add($"Member list limited to status: {StatusLabel(status)}");
            }

            return new ReportData("Membership Report", range.Label, DateTime.Now, filters, summary, new[]
            {
                new ReportTable("Members by plan (current snapshot)",
                    new[] { "Plan", "Price", "Billing", "Active", "On hold", "Inactive", "Total" }, byPlan),
                new ReportTable("Membership requests submitted in range",
                    new[] { "Request type", "Submitted", "Approved / in effect / completed", "Waiting for approval", "Rejected", "Withdrawn" }, activity),
                new ReportTable("Member list",
                    new[] { "Member", "Email", "Plan", "Status", "Contract start", "Visits in range", "Reservations in range", "Last visit" }, detail,
                    "Visits count check-ins marked present or late for sessions that start inside the range.")
            });
        }

        // ---- 14.2 Financial ----------------------------------------------------------------------------------

        private static async Task<ReportData> BuildFinancialAsync(WellnessCenterContext db, ReportRequest request)
        {
            var range = request.Range;
            var records = await (
                from b in db.BillingRecords.AsNoTracking()
                join u in db.Users.AsNoTracking() on b.MemberId equals u.UserId into owner
                from u in owner.DefaultIfEmpty()
                where b.Timestamp >= range.StartUtc && b.Timestamp < range.EndUtcExclusive
                orderby b.Timestamp descending, b.TransactionId descending
                select new { Record = b, Member = u.Name }
            ).ToListAsync();

            // Outstanding balances run up to the end of the range, so a charge from before the range that is still unpaid shows up.
            var unpaid = await (
                from b in db.BillingRecords.AsNoTracking()
                join u in db.Users.AsNoTracking() on b.MemberId equals u.UserId into owner
                from u in owner.DefaultIfEmpty()
                where b.Timestamp < range.EndUtcExclusive
                    && (b.PaymentStatus == BillingPaymentStatus.Pending || b.PaymentStatus == BillingPaymentStatus.Failed)
                select new { Record = b, Member = u.Name, Email = u.Email }
            ).ToListAsync();

            var guestRevenue = (await db.GuestDayPasses.AsNoTracking()
                .Where(g => g.PaymentStatus == BillingPaymentStatus.Paid && g.VisitDate >= range.StartLocal && g.VisitDate < range.EndLocalExclusive
                    && !db.BillingRecords.Any(b => b.GuestDayPassId == g.GuestDayPassId))
                .Select(g => g.Amount)
                .ToListAsync()).Sum();

            static decimal Collected(BillingRecord r) =>
                r.PaymentStatus is BillingPaymentStatus.Paid or BillingPaymentStatus.Refunded ? r.NetAmount : 0m;

            var all = records.Select(r => r.Record).ToList();
            var collected = all.Sum(Collected);
            var refunded = all.Sum(r => r.RefundedAmount);
            var outstandingInRange = all.Where(r => r.IsOutstanding).Sum(r => r.AmountDue);
            var outstandingTotal = unpaid.Sum(u => u.Record.AmountDue);

            var summary = new List<ReportSummaryItem>
            {
                Item("Transactions in range", all.Count),
                Item("Billed (before adjustments)", Money(all.Sum(r => r.Amount))),
                Item("Credits and fees applied", Money(all.Sum(r => r.AdjustedAmount))),
                Item("Collected", Money(collected)),
                Item("Refunded", Money(refunded)),
                Item("Net revenue", Money(collected - refunded)),
                Item("Unpaid from this range", Money(outstandingInRange)),
                Item("Failed payments in range", all.Count(r => r.PaymentStatus == BillingPaymentStatus.Failed)),
                Item("Total outstanding at end of range", Money(outstandingTotal)),
                Item("Guest day passes paid (not in transactions)", Money(guestRevenue))
            };

            var byType = Enum.GetValues<BillingChargeType>().Select(type =>
            {
                var of = all.Where(r => r.ChargeType == type).ToList();
                var typeCollected = of.Sum(Collected);
                var typeRefunded = of.Sum(r => r.RefundedAmount);
                return new[]
                {
                    type.ToString(), of.Count.ToString(), Money(typeCollected), Money(typeRefunded),
                    Money(typeCollected - typeRefunded), Money(of.Where(r => r.IsOutstanding).Sum(r => r.AmountDue))
                };
            }).ToList();

            var byMonth = all
                .GroupBy(r => { var local = BillingService.ToLocal(r.Timestamp); return new DateTime(local.Year, local.Month, 1); })
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var monthCollected = g.Sum(Collected);
                    var monthRefunded = g.Sum(r => r.RefundedAmount);
                    return new[]
                    {
                        g.Key.ToString("MMMM yyyy", CultureInfo.CurrentCulture), g.Count().ToString(), Money(monthCollected),
                        Money(monthRefunded), Money(monthCollected - monthRefunded), Money(g.Where(r => r.IsOutstanding).Sum(r => r.AmountDue))
                    };
                }).ToList();

            var byStatus = Enum.GetValues<BillingPaymentStatus>()
                .Select(status => new { Status = status, Rows = all.Where(r => r.PaymentStatus == status).ToList() })
                .Where(s => s.Rows.Count > 0)
                .Select(s => new[] { s.Status.ToString(), s.Rows.Count.ToString(), Money(s.Rows.Sum(r => r.NetAmount)) })
                .ToList();

            var balances = unpaid
                .Where(u => u.Record.AmountDue > 0)
                .GroupBy(u => u.Record.MemberId)
                .Select(g => new
                {
                    Name = g.First().Member ?? "Unknown member",
                    Email = g.First().Email ?? string.Empty,
                    Count = g.Count(),
                    Failed = g.Count(u => u.Record.PaymentStatus == BillingPaymentStatus.Failed),
                    Due = g.Sum(u => u.Record.AmountDue),
                    Oldest = g.Min(u => u.Record.Timestamp)
                })
                .OrderByDescending(b => b.Due)
                .Select(b => new[]
                {
                    b.Name, b.Email, b.Count.ToString(), b.Failed.ToString(), Money(b.Due),
                    Day(BillingService.ToLocal(b.Oldest)), ((int)(DateTime.UtcNow - b.Oldest).TotalDays).ToString()
                })
                .ToList();

            var transactions = records.Select(r =>
            {
                var b = r.Record;
                return new[]
                {
                    Stamp(b.Timestamp), $"#{b.TransactionId}", r.Member ?? "Unknown member", b.ChargeType.ToString(), b.Description ?? string.Empty,
                    Money(b.Amount), Money(b.AdjustedAmount), Money(b.RefundedAmount), Money(b.NetAmount), b.PaymentStatus.ToString(),
                    string.IsNullOrEmpty(b.CardLast4) ? "n/a" : $"{b.CardBrand} ending {b.CardLast4}", b.FailureReason ?? string.Empty
                };
            }).ToList();

            return new ReportData("Financial Report", range.Label, DateTime.Now, Array.Empty<string>(), summary, new[]
            {
                new ReportTable("Revenue by charge type",
                    new[] { "Charge type", "Transactions", "Collected", "Refunded", "Net revenue", "Unpaid" }, byType),
                new ReportTable("Revenue by month",
                    new[] { "Month", "Transactions", "Collected", "Refunded", "Net revenue", "Unpaid" }, byMonth),
                new ReportTable("Transactions by payment status",
                    new[] { "Status", "Transactions", "Amount after adjustments" }, byStatus),
                new ReportTable("Outstanding balances by member",
                    new[] { "Member", "Email", "Unpaid charges", "Failed charges", "Amount due", "Oldest charge", "Days outstanding" }, balances,
                    "Every unpaid or failed charge up to the end of the range, including charges from before the range."),
                new ReportTable("Transactions",
                    new[] { "Date", "Transaction", "Member", "Type", "Description", "Amount", "Adjustments", "Refunded", "Net", "Status", "Card", "Failure reason" },
                    transactions,
                    "Only the card brand and last four digits are ever stored.")
            });
        }

        // ---- 14.3 Attendance and programs --------------------------------------------------------------------

        private static async Task<ReportData> BuildAttendanceAsync(WellnessCenterContext db, ReportRequest request)
        {
            var range = request.Range;
            var sessionQuery = db.ProgramSessions.AsNoTracking()
                .Where(s => s.StartTime >= range.StartLocal && s.StartTime < range.EndLocalExclusive);
            if (request.ServiceId is int serviceId)
            {
                sessionQuery = sessionQuery.Where(s => s.ServiceId == serviceId);
            }

            var sessions = await (
                from s in sessionQuery
                join c in db.ServiceCatalogs.AsNoTracking() on s.ServiceId equals c.ServiceId
                join u in db.Users.AsNoTracking() on s.InstructorId equals u.UserId into instructor
                from u in instructor.DefaultIfEmpty()
                orderby s.StartTime, s.SessionId
                select new { s.SessionId, s.ServiceId, c.ServiceName, s.StartTime, s.EndTime, s.RoomLocation, s.MaxCapacity, Instructor = u.Name }
            ).ToListAsync();

            var reservations = await (
                from r in db.Reservations.AsNoTracking()
                join s in sessionQuery on r.ProgramSessionId equals s.SessionId
                join u in db.Users.AsNoTracking() on r.MemberId equals u.UserId into owner
                from u in owner.DefaultIfEmpty()
                select new { r.ProgramSessionId, r.MemberId, Name = u.Name, r.Status, r.ReservationDate }
            ).ToListAsync();

            var logs = await (
                from l in db.AttendanceLogs.AsNoTracking()
                join s in sessionQuery on l.SessionId equals s.SessionId
                join u in db.Users.AsNoTracking() on l.ParticipantId equals u.UserId into owner
                from u in owner.DefaultIfEmpty()
                select new { l.SessionId, l.ParticipantId, Name = u.Name, l.Status, l.IsUnregistered }
            ).ToListAsync();

            var now = DateTime.Now;
            bool Enrolled(ReservationStatus status) => status is ReservationStatus.Confirmed or ReservationStatus.Expired;

            var perSession = sessions.Select(s =>
            {
                var res = reservations.Where(r => r.ProgramSessionId == s.SessionId).ToList();
                var log = logs.Where(l => l.SessionId == s.SessionId).ToList();
                var registered = log.Where(l => !l.IsUnregistered).ToList();
                return new
                {
                    Session = s,
                    Enrolled = res.Count(r => Enrolled(r.Status)),
                    Waitlisted = res.Count(r => r.Status == ReservationStatus.Waitlisted),
                    Present = registered.Count(l => l.Status == AttendanceStatus.Present),
                    Late = registered.Count(l => l.Status == AttendanceStatus.Late),
                    Absent = registered.Count(l => l.Status == AttendanceStatus.Absent),
                    NoShow = registered.Count(l => l.Status == AttendanceStatus.NoShow),
                    WalkIns = log.Count(l => l.IsUnregistered)
                };
            }).ToList();

            var totalEnrolled = perSession.Sum(s => s.Enrolled);
            var totalCapacity = perSession.Sum(s => s.Session.MaxCapacity);
            var attended = perSession.Sum(s => s.Present + s.Late);
            var recorded = perSession.Sum(s => s.Present + s.Late + s.Absent + s.NoShow);

            var summary = new List<ReportSummaryItem>
            {
                Item("Sessions in range", perSession.Count),
                Item("Sessions with attendance recorded", perSession.Count(s => s.Present + s.Late + s.Absent + s.NoShow + s.WalkIns > 0)),
                Item("Enrolled participants", totalEnrolled),
                Item("On waitlists", perSession.Sum(s => s.Waitlisted)),
                Item("Capacity used", Percent(totalEnrolled, totalCapacity)),
                Item("Present", perSession.Sum(s => s.Present)),
                Item("Late", perSession.Sum(s => s.Late)),
                Item("Absent", perSession.Sum(s => s.Absent)),
                Item("No-shows", perSession.Sum(s => s.NoShow)),
                Item("Walk-ins (not registered)", perSession.Sum(s => s.WalkIns)),
                Item("Attendance rate (of recorded)", Percent(attended, recorded))
            };

            var byProgram = perSession.GroupBy(s => s.Session.ServiceName).OrderBy(g => g.Key).Select(g =>
            {
                var present = g.Sum(s => s.Present);
                var late = g.Sum(s => s.Late);
                var rec = present + late + g.Sum(s => s.Absent) + g.Sum(s => s.NoShow);
                return new[]
                {
                    g.Key, g.Count().ToString(), g.Sum(s => s.Session.MaxCapacity).ToString(), g.Sum(s => s.Enrolled).ToString(),
                    g.Sum(s => s.Waitlisted).ToString(), Percent(g.Sum(s => s.Enrolled), g.Sum(s => s.Session.MaxCapacity)),
                    present.ToString(), late.ToString(), g.Sum(s => s.Absent).ToString(), g.Sum(s => s.NoShow).ToString(),
                    g.Sum(s => s.WalkIns).ToString(), Percent(present + late, rec)
                };
            }).ToList();

            var byRoom = perSession.GroupBy(s => s.Session.RoomLocation).OrderBy(g => g.Key).Select(g => new[]
            {
                g.Key, g.Count().ToString(), g.Sum(s => s.Session.MaxCapacity).ToString(), g.Sum(s => s.Enrolled).ToString(),
                Percent(g.Sum(s => s.Enrolled), g.Sum(s => s.Session.MaxCapacity)), g.Sum(s => s.Present + s.Late).ToString()
            }).ToList();

            var bySession = perSession.Select(s => new[]
            {
                Day(s.Session.StartTime), $"{s.Session.StartTime:h:mm tt} - {s.Session.EndTime:h:mm tt}", s.Session.ServiceName, s.Session.RoomLocation,
                s.Session.Instructor ?? "Unassigned", s.Session.MaxCapacity.ToString(), s.Enrolled.ToString(), s.Waitlisted.ToString(),
                s.Present.ToString(), s.Late.ToString(), s.Absent.ToString(), s.NoShow.ToString(), s.WalkIns.ToString()
            }).ToList();

            var roster = new List<string[]>();
            foreach (var s in sessions)
            {
                var sessionLogs = logs.Where(l => l.SessionId == s.SessionId).ToDictionary(l => l.ParticipantId, l => l);
                foreach (var r in reservations.Where(r => r.ProgramSessionId == s.SessionId && r.Status != ReservationStatus.Cancelled).OrderBy(r => r.ReservationDate))
                {
                    var attendance = sessionLogs.TryGetValue(r.MemberId, out var log)
                        ? log.Status.ToString()
                        : s.EndTime > now ? "Upcoming" : r.Status == ReservationStatus.Waitlisted ? "Waitlisted" : "Not recorded";
                    roster.Add(new[]
                    {
                        Day(s.StartTime), s.ServiceName, s.RoomLocation, r.Name ?? "Unknown member", r.Status.ToString(),
                        Stamp(r.ReservationDate), attendance
                    });
                }

                foreach (var walkIn in sessionLogs.Values.Where(l => l.IsUnregistered && !reservations.Any(r => r.ProgramSessionId == s.SessionId && r.MemberId == l.ParticipantId)))
                {
                    roster.Add(new[] { Day(s.StartTime), s.ServiceName, s.RoomLocation, walkIn.Name ?? "Unknown member", "Walk-in", "n/a", walkIn.Status.ToString() });
                }
            }

            var filters = new List<string>();
            if (request.ServiceId is int filteredService)
            {
                var name = await db.ServiceCatalogs.AsNoTracking().Where(c => c.ServiceId == filteredService).Select(c => c.ServiceName).FirstOrDefaultAsync();
                filters.Add($"Limited to program: {name ?? "Unknown"}");
            }

            return new ReportData("Attendance & Program Report", range.Label, DateTime.Now, filters, summary, new[]
            {
                new ReportTable("Programs",
                    new[] { "Program", "Sessions", "Capacity", "Enrolled", "Waitlisted", "Capacity used", "Present", "Late", "Absent", "No-show", "Walk-ins", "Attendance rate" },
                    byProgram, "The attendance rate only counts registered participants whose attendance was recorded."),
                new ReportTable("Facility utilization by room",
                    new[] { "Room", "Sessions", "Capacity", "Enrolled", "Capacity used", "Attended" }, byRoom),
                new ReportTable("Sessions",
                    new[] { "Date", "Time", "Program", "Room", "Instructor", "Capacity", "Enrolled", "Waitlisted", "Present", "Late", "Absent", "No-show", "Walk-ins" },
                    bySession),
                new ReportTable("Enrollment",
                    new[] { "Date", "Program", "Room", "Participant", "Enrollment", "Enrolled on", "Attendance" }, roster)
            });
        }
    }
}
