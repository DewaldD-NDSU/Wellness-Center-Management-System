using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Payments;

namespace Wellness_Center_Management_System.Services
{
    public enum PaymentOutcome
    {
        Approved,
        Declined,
        InvalidCard,
        NotAllowed,
        NotFound,
        NotPayable,
        Conflict
    }

    public sealed record PaymentResult(PaymentOutcome Outcome, BillingRecord? Record, string Message);

    public enum PayKind
    {
        Membership,
        Program,
        Outstanding
    }

    // What the desk chose to collect. The amount is never part of the request: it is worked out on the server.
    public sealed record PaySource(PayKind Kind, int? ReservationId = null, int? TransactionId = null);

    public sealed record ChargeQuote(
        decimal Amount, string Description, BillingChargeType Type, int? ReservationId, int? TransactionId, int? GuestDayPassId = null);

    public sealed record UnpaidProgram(
        int ReservationId, int ParticipantId, string ParticipantName, string ServiceName, DateTime Start, decimal Price);

    public sealed record Payables(
        Member Member, MembershipPlan? Plan, string? MembershipNote, List<BillingRecord> Outstanding, List<UnpaidProgram> Programs);

    public sealed record ReceiptView(
        BillingRecord Record, string MemberName, string MemberEmail, string? TakenBy, List<BillingAdjustment> Adjustments);

    public sealed record OutstandingBalance(
        int MemberId, string MemberName, int Charges, decimal TotalDue, DateTime Oldest, int Failed);

    public sealed record FailedAlert(BillingRecord Record, string MemberName);

    public sealed record MemberDirectoryRow(
        int UserId, string Name, string Email, MemberMembershipStatus Status, string? PlanName, decimal OwesAmount);

    // Who may see and change financial records. Decided on the server from the signed-in account, never from the browser.
    public static class BillingAccess
    {
        // A manager (or the administrator) is the only role that can approve adjustments and run recurring billing.
        public static Task<bool> IsManagerAsync(WellnessCenterContext db, int userId) =>
            TrainerBookingService.IsManagerAsync(db, userId);

        // Front-desk staff and managers can take payments and raise refund or adjustment requests.
        public static Task<bool> IsBillingStaffAsync(WellnessCenterContext db, int userId) =>
            db.Staff.AnyAsync(s => s.UserId == userId
                && s.Status != StaffStatus.Inactive
                && (s.Role == RoleCatalog.Administrator || s.Role == RoleCatalog.Manager || s.Role.Contains("Front Desk")));

        // The member whose billing the signed-in account may see: a member's own, or the guardian's for a household login.
        public static async Task<int?> ResolveOwnerAsync(WellnessCenterContext db, int userId)
        {
            if (await db.Members.AnyAsync(m => m.UserId == userId))
            {
                return userId;
            }

            return await db.HouseholdAccounts.AsNoTracking()
                .Where(h => h.UserId == userId && h.AccountStatus == HouseholdAccountStatus.Active)
                .Select(h => (int?)h.PrimaryGuardianId)
                .FirstOrDefaultAsync();
        }

        public static async Task<bool> CanViewAsync(WellnessCenterContext db, int userId, int recordMemberId) =>
            await ResolveOwnerAsync(db, userId) == recordMemberId || await IsBillingStaffAsync(db, userId);
    }

    public static class BillingService
    {
        public const string Currency = "USD";

        // Stored times are UTC; this is what members and staff see.
        public static DateTime ToLocal(DateTime stored) => DateTime.SpecifyKind(stored, DateTimeKind.Utc).ToLocalTime();

        public static bool HasReceipt(BillingRecord record) =>
            record.PaymentStatus is BillingPaymentStatus.Paid or BillingPaymentStatus.Refunded;

        // ---- Member billing history -------------------------------------------------------------------------

        public static Task<List<BillingRecord>> GetHistoryAsync(WellnessCenterContext db, int ownerId) =>
            db.BillingRecords.AsNoTracking()
                .Where(b => b.MemberId == ownerId)
                .OrderByDescending(b => b.Timestamp)
                .ThenByDescending(b => b.TransactionId)
                .ToListAsync();

        public static Task<List<BillingAdjustment>> GetAdjustmentsForMemberAsync(WellnessCenterContext db, int ownerId) =>
            db.BillingAdjustments.AsNoTracking()
                .Where(a => a.MemberId == ownerId)
                .OrderByDescending(a => a.RequestedAt)
                .ToListAsync();

        // Returns null both when the receipt doesn't exist and when the caller isn't allowed to see it,
        // so nobody can discover which transaction numbers exist.
        public static async Task<ReceiptView?> GetReceiptAsync(WellnessCenterContext db, int userId, int transactionId)
        {
            var record = await db.BillingRecords.AsNoTracking().FirstOrDefaultAsync(b => b.TransactionId == transactionId);
            if (record is null || !HasReceipt(record) || !await BillingAccess.CanViewAsync(db, userId, record.MemberId))
            {
                return null;
            }

            var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == record.MemberId);
            var takenBy = record.RecordedByStaffId is int staffId
                ? await db.Staff.AsNoTracking().Where(s => s.UserId == staffId).Select(s => s.Name).FirstOrDefaultAsync()
                : null;
            var adjustments = await db.BillingAdjustments.AsNoTracking()
                .Where(a => a.TransactionId == transactionId && a.Status == AdjustmentStatus.Approved)
                .OrderBy(a => a.DecidedAt)
                .ToListAsync();

            return new ReceiptView(record, member?.Name ?? "Member", member?.Email ?? string.Empty, takenBy, adjustments);
        }

        // ---- Charges ---------------------------------------------------------------------------------------

        // Works out what is owed for the chosen item from the plan, the service price or the unpaid charge itself.
        public static async Task<(ChargeQuote? Quote, string? Error)> QuoteAsync(
            WellnessCenterContext db, int memberId, PaySource source)
        {
            switch (source.Kind)
            {
                case PayKind.Membership:
                {
                    var member = await db.Members.AsNoTracking().Include(m => m.MembershipPlan)
                        .FirstOrDefaultAsync(m => m.UserId == memberId);
                    if (member is null)
                    {
                        return (null, "That member could not be found.");
                    }

                    if (member.MembershipStatus == MemberMembershipStatus.Inactive)
                    {
                        return (null, "This membership is inactive. Reactivate it before taking a payment.");
                    }

                    if (member.MembershipStatus == MemberMembershipStatus.Holding)
                    {
                        return (null, "This membership is on hold, so no dues are collected. The member can end the hold from My Membership.");
                    }

                    if (member.MembershipPlan is not { } plan)
                    {
                        return (null, "This member has no membership plan to bill.");
                    }

                    return (new ChargeQuote(plan.Price, $"{plan.PlanName} membership ({plan.BillingFrequency})",
                        BillingChargeType.Membership, null, null), null);
                }

                case PayKind.Program:
                {
                    if (source.ReservationId is not int reservationId)
                    {
                        return (null, "Choose a program registration to pay for.");
                    }

                    var reservation = await db.Reservations.AsNoTracking()
                        .FirstOrDefaultAsync(r => r.ReservationId == reservationId);
                    if (reservation is null || reservation.Status != ReservationStatus.Confirmed)
                    {
                        return (null, "That registration is not active.");
                    }

                    var participant = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.UserId == reservation.MemberId);
                    var isPayer = participant is not null
                        && (participant.UserId == memberId
                            || (participant.LinkedHouseholdId is int householdId
                                && await db.Households.AnyAsync(h => h.HouseholdId == householdId && h.PrimaryGuardianId == memberId)));
                    if (!isPayer)
                    {
                        return (null, "That registration doesn't belong to this member or their household.");
                    }

                    var billed = await db.BillingRecords.AsNoTracking()
                        .Where(b => b.ReservationId == reservationId)
                        .Select(b => (BillingPaymentStatus?)b.PaymentStatus)
                        .FirstOrDefaultAsync();
                    if (billed is not null)
                    {
                        return (null, billed == BillingPaymentStatus.Paid
                            ? "This registration has already been paid."
                            : "This registration already has a charge. Pay it from the outstanding balances.");
                    }

                    var details = await (
                        from s in db.ProgramSessions.AsNoTracking()
                        join c in db.ServiceCatalogs.AsNoTracking() on s.ServiceId equals c.ServiceId
                        where s.SessionId == reservation.ProgramSessionId
                        select new { c.ServiceName, c.Price, s.StartTime }
                    ).FirstOrDefaultAsync();
                    if (details is null || details.Price <= 0)
                    {
                        return (null, "This program has no fee to collect.");
                    }

                    var who = participant!.UserId == memberId ? string.Empty : $" for {participant.Name}";
                    return (new ChargeQuote(details.Price, $"{details.ServiceName} on {details.StartTime:MMM d}{who}",
                        BillingChargeType.Program, reservationId, null), null);
                }

                default:
                {
                    if (source.TransactionId is not int transactionId)
                    {
                        return (null, "Choose an outstanding charge to pay.");
                    }

                    var record = await db.BillingRecords.AsNoTracking()
                        .FirstOrDefaultAsync(b => b.TransactionId == transactionId && b.MemberId == memberId);
                    if (record is null || !record.IsOutstanding || record.AmountDue <= 0)
                    {
                        return (null, "That charge is not outstanding.");
                    }

                    return (new ChargeQuote(record.AmountDue, record.Description ?? "Outstanding balance",
                        record.ChargeType, record.ReservationId, transactionId), null);
                }
            }
        }

        // Everything the desk can collect for a member (and their household's program fees).
        public static async Task<Payables?> GetPayablesAsync(WellnessCenterContext db, int memberId)
        {
            var member = await db.Members.AsNoTracking().Include(m => m.MembershipPlan)
                .FirstOrDefaultAsync(m => m.UserId == memberId);
            if (member is null)
            {
                return null;
            }

            var outstanding = (await db.BillingRecords.AsNoTracking()
                .Where(b => b.MemberId == memberId
                    && (b.PaymentStatus == BillingPaymentStatus.Pending || b.PaymentStatus == BillingPaymentStatus.Failed))
                .OrderBy(b => b.Timestamp)
                .ToListAsync())
                .Where(b => b.AmountDue > 0)
                .ToList();

            var householdIds = await db.Households.AsNoTracking()
                .Where(h => h.PrimaryGuardianId == memberId)
                .Select(h => h.HouseholdId)
                .ToListAsync();
            var people = await db.Members.AsNoTracking()
                .Where(m => m.UserId == memberId || (m.LinkedHouseholdId != null && householdIds.Contains(m.LinkedHouseholdId.Value)))
                .Select(m => new { m.UserId, m.Name })
                .ToListAsync();
            var personIds = people.Select(p => p.UserId).ToList();

            var rows = await (
                from r in db.Reservations.AsNoTracking()
                join s in db.ProgramSessions.AsNoTracking() on r.ProgramSessionId equals s.SessionId
                join c in db.ServiceCatalogs.AsNoTracking() on s.ServiceId equals c.ServiceId
                where personIds.Contains(r.MemberId) && r.Status == ReservationStatus.Confirmed && c.Price > 0
                orderby s.StartTime
                select new { r.ReservationId, r.MemberId, c.ServiceName, s.StartTime, c.Price }
            ).ToListAsync();

            var reservationIds = rows.Select(r => r.ReservationId).ToList();
            var alreadyCharged = (await db.BillingRecords.AsNoTracking()
                .Where(b => b.ReservationId != null && reservationIds.Contains(b.ReservationId.Value))
                .Select(b => b.ReservationId!.Value)
                .ToListAsync()).ToHashSet();

            var names = people.ToDictionary(p => p.UserId, p => p.Name);
            var programs = rows
                .Where(r => !alreadyCharged.Contains(r.ReservationId))
                .Select(r => new UnpaidProgram(r.ReservationId, r.MemberId, names[r.MemberId], r.ServiceName, r.StartTime, r.Price))
                .ToList();

            var lastMembership = await db.BillingRecords.AsNoTracking()
                .Where(b => b.MemberId == memberId && b.ChargeType == BillingChargeType.Membership
                    && b.PaymentStatus == BillingPaymentStatus.Paid)
                .OrderByDescending(b => b.Timestamp)
                .Select(b => new { b.Amount, b.Timestamp })
                .FirstOrDefaultAsync();
            var note = lastMembership is null
                ? null
                : $"The last membership payment ({lastMembership.Amount:C}) was recorded on {ToLocal(lastMembership.Timestamp):MMM d, yyyy}.";

            return new Payables(member, member.MembershipPlan, note, outstanding, programs);
        }

        // Takes a payment at the desk. The card details are used once to get a token and are never saved.
        public static async Task<PaymentResult> ProcessPaymentAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int actingStaffId, int memberId, PaySource source, CardDetails card)
        {
            if (!await BillingAccess.IsBillingStaffAsync(db, actingStaffId))
            {
                return new PaymentResult(PaymentOutcome.NotAllowed, null, "Only front-desk staff and managers can take payments.");
            }

            var (quote, error) = await QuoteAsync(db, memberId, source);
            if (quote is null)
            {
                return new PaymentResult(PaymentOutcome.NotPayable, null, error ?? "Nothing to collect.");
            }

            var token = await gateway.TokenizeAsync(card);
            if (!token.Success)
            {
                return new PaymentResult(PaymentOutcome.InvalidCard, null, token.Error ?? "The card could not be read.");
            }

            return await ChargeAndRecordAsync(db, gateway, memberId, quote, token.Token!, token.Brand, token.Last4, actingStaffId, null);
        }

        // Charges a token and records the result. A schedule, when given, is advanced in the same save as the charge,
        // so a charge can never be recorded without the schedule moving on.
        internal static async Task<PaymentResult> ChargeAndRecordAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int memberId, ChargeQuote quote, string paymentToken,
            string? brand, string? last4, int? staffId, BillingSchedule? schedule)
        {
            BillingRecord record;
            if (quote.TransactionId is int existingId)
            {
                record = await db.BillingRecords.FirstAsync(b => b.TransactionId == existingId && b.MemberId == memberId);
                if (!record.IsOutstanding)
                {
                    return new PaymentResult(PaymentOutcome.NotPayable, record, "That charge is no longer outstanding.");
                }
            }
            else
            {
                record = new BillingRecord
                {
                    MemberId = memberId,
                    Amount = quote.Amount,
                    Currency = Currency,
                    Timestamp = DateTime.UtcNow,
                    PaymentToken = "pending",
                    PaymentStatus = BillingPaymentStatus.Pending,
                    ChargeType = quote.Type,
                    Description = quote.Description,
                    ReservationId = quote.ReservationId,
                    GuestDayPassId = quote.GuestDayPassId,
                    BillingScheduleId = schedule?.ScheduleId,
                    RecordedByStaffId = staffId
                };
                db.BillingRecords.Add(record);
                await db.SaveChangesAsync();
            }

            var charge = await gateway.ChargeAsync(paymentToken, quote.Amount, Currency, quote.Description);

            record.CardBrand = brand;
            record.CardLast4 = last4;
            record.RecordedByStaffId = staffId ?? record.RecordedByStaffId;

            if (charge.Success)
            {
                record.ProcessPayment(true, charge.Reference, null);

                // A paid guest-pass fee turns the pass on in the same save as the payment.
                if (record.GuestDayPassId is int guestPassId)
                {
                    await GuestPassService.MarkPaidAsync(db, guestPassId);
                }
            }
            else
            {
                // A new failure raises a fresh alert, even on a charge that failed before.
                record.ProcessPayment(false, null, Truncate(charge.FailureReason ?? "The payment was declined.", 200));
            }

            if (schedule is not null)
            {
                RecurringBillingService.ApplyResult(schedule, charge.Success, record.FailureReason);
            }

            try
            {
                await NotificationEvents.QueuePaymentResultAsync(db, record, schedule);
                await db.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException)
            {
                return new PaymentResult(PaymentOutcome.Conflict, record,
                    "This charge was changed by someone else while the payment was processed. Check the billing history before trying again.");
            }

            return charge.Success
                ? new PaymentResult(PaymentOutcome.Approved, record, $"Payment of {quote.Amount:C} approved.")
                : new PaymentResult(PaymentOutcome.Declined, record, record.FailureReason!);
        }

        // ---- Balances and failed-payment alerts -------------------------------------------------------------

        public static async Task<List<OutstandingBalance>> GetOutstandingAsync(WellnessCenterContext db)
        {
            var records = (await db.BillingRecords.AsNoTracking()
                .Where(b => b.PaymentStatus == BillingPaymentStatus.Pending || b.PaymentStatus == BillingPaymentStatus.Failed)
                .ToListAsync())
                .Where(b => b.AmountDue > 0)
                .ToList();

            var memberIds = records.Select(r => r.MemberId).Distinct().ToList();
            var names = await db.Members.AsNoTracking()
                .Where(m => memberIds.Contains(m.UserId))
                .ToDictionaryAsync(m => m.UserId, m => m.Name);

            return records
                .GroupBy(r => r.MemberId)
                .Select(g => new OutstandingBalance(
                    g.Key, names.GetValueOrDefault(g.Key, "Unknown member"), g.Count(), g.Sum(r => r.AmountDue),
                    g.Min(r => r.Timestamp), g.Count(r => r.PaymentStatus == BillingPaymentStatus.Failed)))
                .OrderByDescending(o => o.TotalDue)
                .ToList();
        }

        public static async Task<List<FailedAlert>> GetFailedAlertsAsync(WellnessCenterContext db)
        {
            var failed = await db.BillingRecords.AsNoTracking()
                .Where(b => b.PaymentStatus == BillingPaymentStatus.Failed && b.AlertAcknowledgedAt == null)
                .OrderByDescending(b => b.Timestamp)
                .ToListAsync();

            var memberIds = failed.Select(f => f.MemberId).Distinct().ToList();
            var names = await db.Members.AsNoTracking()
                .Where(m => memberIds.Contains(m.UserId))
                .ToDictionaryAsync(m => m.UserId, m => m.Name);

            return failed.Select(f => new FailedAlert(f, names.GetValueOrDefault(f.MemberId, "Unknown member"))).ToList();
        }

        public static Task<int> CountFailedAlertsAsync(WellnessCenterContext db) =>
            db.BillingRecords.CountAsync(b => b.PaymentStatus == BillingPaymentStatus.Failed && b.AlertAcknowledgedAt == null);

        public static async Task<bool> AcknowledgeAlertAsync(WellnessCenterContext db, int actingStaffId, int transactionId)
        {
            if (!await BillingAccess.IsBillingStaffAsync(db, actingStaffId))
            {
                return false;
            }

            var record = await db.BillingRecords.FirstOrDefaultAsync(b => b.TransactionId == transactionId);
            if (record is null || record.PaymentStatus != BillingPaymentStatus.Failed)
            {
                return false;
            }

            record.AlertAcknowledgedAt = DateTime.UtcNow;
            record.AlertAcknowledgedByStaffId = actingStaffId;

            try
            {
                await db.SaveChangesAsync();
                return true;
            }
            catch (DbUpdateConcurrencyException)
            {
                return false;
            }
        }

        // Every member with their plan and what they currently owe, so the desk can pick someone instead of searching.
        public static async Task<List<MemberDirectoryRow>> GetMemberDirectoryAsync(WellnessCenterContext db)
        {
            var owed = (await GetOutstandingAsync(db)).ToDictionary(o => o.MemberId, o => o.TotalDue);

            var members = await db.Members.AsNoTracking()
                .Include(m => m.MembershipPlan)
                .OrderBy(m => m.Name)
                .ToListAsync();

            return members
                .Select(m => new MemberDirectoryRow(
                    m.UserId, m.Name, m.Email, m.MembershipStatus, m.MembershipPlan?.PlanName, owed.GetValueOrDefault(m.UserId)))
                .ToList();
        }

        internal static string Truncate(string value, int length) => value.Length <= length ? value : value[..length];
    }
}
