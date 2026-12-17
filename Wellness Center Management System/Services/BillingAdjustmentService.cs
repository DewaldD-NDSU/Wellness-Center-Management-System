using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Payments;

namespace Wellness_Center_Management_System.Services
{
    public enum AdjustmentOutcome
    {
        // Waiting for a manager's decision.
        Submitted,
        // Approved and applied to the account.
        Applied,
        Rejected,
        NotFound,
        NotAllowed,
        Invalid,
        AlreadyDecided,
        GatewayFailed,
        Conflict
    }

    public sealed record AdjustmentResult(AdjustmentOutcome Outcome, string Message);

    public sealed record AdjustmentRow(
        BillingAdjustment Adjustment, string MemberName, string ChargeDescription, decimal ChargeAmount, BillingPaymentStatus ChargeStatus);

    // Refunds and adjustments need approval. Staff and members raise requests, only a manager decides them, and nobody
    // decides their own. Every request and decision is kept as a row that is never edited afterwards (the audit log).
    public static class BillingAdjustmentService
    {
        public const decimal MaxFee = 10000m;

        public static async Task<AdjustmentResult> RequestAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int actingUserId, int transactionId,
            AdjustmentType type, decimal amount, string reason)
        {
            reason = (reason ?? string.Empty).Trim();
            amount = Math.Round(amount, 2);
            if (reason.Length < 5 || reason.Length > 500)
            {
                return new AdjustmentResult(AdjustmentOutcome.Invalid, "Give a reason of at least 5 characters (500 at most).");
            }

            if (amount <= 0)
            {
                return new AdjustmentResult(AdjustmentOutcome.Invalid, "The amount must be greater than zero.");
            }

            var record = await db.BillingRecords.FirstOrDefaultAsync(b => b.TransactionId == transactionId);
            if (record is null)
            {
                return new AdjustmentResult(AdjustmentOutcome.NotFound, "That transaction could not be found.");
            }

            string requesterName, requesterRole;
            var isManager = false;

            var staff = await db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == actingUserId);
            if (staff is not null)
            {
                if (!await BillingAccess.IsBillingStaffAsync(db, actingUserId))
                {
                    return new AdjustmentResult(AdjustmentOutcome.NotAllowed, "Only front-desk staff and administrators can request adjustments.");
                }

                requesterName = staff.Name;
                requesterRole = staff.Role;
                isManager = staff.Role == "Administrator";
            }
            else
            {
                // A member may only ask for a refund of their own paid charge.
                var owner = await BillingAccess.ResolveOwnerAsync(db, actingUserId);
                if (owner != record.MemberId)
                {
                    return new AdjustmentResult(AdjustmentOutcome.NotFound, "That transaction could not be found.");
                }

                if (type != AdjustmentType.Refund)
                {
                    return new AdjustmentResult(AdjustmentOutcome.NotAllowed, "Members can only request refunds.");
                }

                requesterName = await db.Users.AsNoTracking().Where(u => u.UserId == actingUserId).Select(u => u.Name).FirstAsync();
                requesterRole = "Member";
            }

            var problem = Validate(record, type, amount);
            if (problem is not null)
            {
                return new AdjustmentResult(AdjustmentOutcome.Invalid, problem);
            }

            if (await db.BillingAdjustments.AnyAsync(a => a.TransactionId == transactionId && a.Status == AdjustmentStatus.Pending))
            {
                return new AdjustmentResult(AdjustmentOutcome.Invalid, "This transaction already has a request waiting for approval.");
            }

            var adjustment = new BillingAdjustment
            {
                TransactionId = transactionId,
                MemberId = record.MemberId,
                Type = type,
                Amount = amount,
                Reason = reason,
                Status = AdjustmentStatus.Pending,
                RequestedById = actingUserId,
                RequestedByName = requesterName,
                RequestedByRole = BillingService.Truncate(requesterRole, 50),
                RequestedAt = DateTime.UtcNow
            };
            db.BillingAdjustments.Add(adjustment);

            if (!isManager)
            {
                var saved = await SaveAsync(db);
                return saved ?? new AdjustmentResult(AdjustmentOutcome.Submitted, "Request sent. A manager will review it.");
            }

            // A manager is the approving authority, so their own request is approved on the spot. The log still shows
            // who raised and who approved it (the same person), so it can be told apart from a reviewed request.
            adjustment.DecidedById = actingUserId;
            adjustment.DecidedByName = requesterName;
            adjustment.DecisionNote = "Raised and approved by a manager.";
            return await ApproveAsync(db, gateway, adjustment, record);
        }

        public static async Task<AdjustmentResult> DecideAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int actingUserId, int adjustmentId, bool approve, string? note)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return new AdjustmentResult(AdjustmentOutcome.NotAllowed, "Only a manager can approve or reject adjustments.");
            }

            var adjustment = await db.BillingAdjustments.FirstOrDefaultAsync(a => a.AdjustmentId == adjustmentId);
            if (adjustment is null)
            {
                return new AdjustmentResult(AdjustmentOutcome.NotFound, "That request could not be found.");
            }

            if (adjustment.Status != AdjustmentStatus.Pending)
            {
                return new AdjustmentResult(AdjustmentOutcome.AlreadyDecided, "This request has already been decided.");
            }

            if (adjustment.RequestedById == actingUserId)
            {
                return new AdjustmentResult(AdjustmentOutcome.NotAllowed, "You can't decide a request you raised yourself.");
            }

            note = note?.Trim();
            if (!approve && (note is null || note.Length < 3))
            {
                return new AdjustmentResult(AdjustmentOutcome.Invalid, "Give a short reason for rejecting the request.");
            }

            var managerName = await db.Staff.AsNoTracking().Where(s => s.UserId == actingUserId).Select(s => s.Name).FirstAsync();
            adjustment.DecidedById = actingUserId;
            adjustment.DecidedByName = managerName;
            adjustment.DecidedAt = DateTime.UtcNow;
            adjustment.DecisionNote = note is { Length: > 0 } ? BillingService.Truncate(note, 500) : null;

            if (!approve)
            {
                adjustment.Status = AdjustmentStatus.Rejected;
                return await SaveAsync(db) ?? new AdjustmentResult(AdjustmentOutcome.Rejected, "Request rejected.");
            }

            var record = await db.BillingRecords.FirstOrDefaultAsync(b => b.TransactionId == adjustment.TransactionId);
            if (record is null)
            {
                return new AdjustmentResult(AdjustmentOutcome.NotFound, "The charge for this request no longer exists.");
            }

            return await ApproveAsync(db, gateway, adjustment, record);
        }

        // Applies the adjustment to the charge and marks it approved, in one save.
        private static async Task<AdjustmentResult> ApproveAsync(
            WellnessCenterContext db, IPaymentGateway gateway, BillingAdjustment adjustment, BillingRecord record)
        {
            // The charge may have changed since the request was made.
            var problem = Validate(record, adjustment.Type, adjustment.Amount);
            if (problem is not null)
            {
                db.Entry(adjustment).State = adjustment.AdjustmentId == 0 ? EntityState.Detached : EntityState.Unchanged;
                return new AdjustmentResult(AdjustmentOutcome.Invalid, $"{problem} Reject this request instead.");
            }

            switch (adjustment.Type)
            {
                case AdjustmentType.Refund:
                    var refund = await gateway.RefundAsync(record.PaymentToken, adjustment.Amount, record.Currency);
                    if (!refund.Success)
                    {
                        db.Entry(adjustment).State = adjustment.AdjustmentId == 0 ? EntityState.Detached : EntityState.Unchanged;
                        return new AdjustmentResult(AdjustmentOutcome.GatewayFailed,
                            $"The payment gateway couldn't process the refund: {refund.FailureReason}");
                    }

                    adjustment.GatewayReference = refund.Reference;
                    record.RefundedAmount += adjustment.Amount;
                    if (record.RefundedAmount >= record.NetAmount)
                    {
                        record.PaymentStatus = BillingPaymentStatus.Refunded;
                        if (record.GuestDayPassId is int refundedPassId)
                        {
                            await GuestPassService.CancelAsync(db, refundedPassId, BillingPaymentStatus.Refunded);
                        }
                    }

                    break;

                case AdjustmentType.Credit:
                    record.AdjustedAmount -= adjustment.Amount;
                    if (record.NetAmount <= 0)
                    {
                        record.PaymentStatus = BillingPaymentStatus.Waived;
                        if (record.GuestDayPassId is int waivedPassId)
                        {
                            await GuestPassService.MarkPaidAsync(db, waivedPassId, BillingPaymentStatus.Waived);
                        }
                    }

                    break;

                default:
                    record.AdjustedAmount += adjustment.Amount;
                    break;
            }

            adjustment.Status = AdjustmentStatus.Approved;
            adjustment.DecidedAt ??= DateTime.UtcNow;
            await NotificationEvents.QueueAdjustmentAppliedAsync(db, adjustment, record);

            var failed = await SaveAsync(db);
            return failed ?? new AdjustmentResult(AdjustmentOutcome.Applied, $"{Describe(adjustment.Type)} of {adjustment.Amount:C} approved and applied.");
        }

        // Returns why the adjustment can't apply to the charge, or null when it can.
        private static string? Validate(BillingRecord record, AdjustmentType type, decimal amount)
        {
            switch (type)
            {
                case AdjustmentType.Refund:
                    if (record.PaymentStatus != BillingPaymentStatus.Paid)
                    {
                        return "Only a paid charge can be refunded.";
                    }

                    return amount > record.RefundableAmount
                        ? $"The refund is more than the {record.RefundableAmount:C} still refundable."
                        : null;

                case AdjustmentType.Credit:
                    if (!record.IsOutstanding)
                    {
                        return "A credit can only reduce a charge that is still unpaid.";
                    }

                    return amount > record.AmountDue ? $"The credit is more than the {record.AmountDue:C} still owed." : null;

                default:
                    if (!record.IsOutstanding)
                    {
                        return "A fee can only be added to a charge that is still unpaid.";
                    }

                    return amount > MaxFee ? $"A fee can't be more than {MaxFee:C}." : null;
            }
        }

        public static string Describe(AdjustmentType type) => type switch
        {
            AdjustmentType.Refund => "Refund",
            AdjustmentType.Credit => "Credit",
            _ => "Fee"
        };

        // The adjustment log with enough context to read on its own, newest first.
        public static async Task<List<AdjustmentRow>> GetLogAsync(WellnessCenterContext db, AdjustmentStatus? status = null)
        {
            var query = db.BillingAdjustments.AsNoTracking().AsQueryable();
            if (status is not null)
            {
                query = query.Where(a => a.Status == status);
            }

            var adjustments = await query.OrderByDescending(a => a.RequestedAt).Take(300).ToListAsync();
            var memberIds = adjustments.Select(a => a.MemberId).Distinct().ToList();
            var transactionIds = adjustments.Select(a => a.TransactionId).Distinct().ToList();

            var names = await db.Members.AsNoTracking()
                .Where(m => memberIds.Contains(m.UserId))
                .ToDictionaryAsync(m => m.UserId, m => m.Name);
            var records = await db.BillingRecords.AsNoTracking()
                .Where(b => transactionIds.Contains(b.TransactionId))
                .ToDictionaryAsync(b => b.TransactionId);

            return adjustments.Select(a =>
            {
                records.TryGetValue(a.TransactionId, out var record);
                return new AdjustmentRow(
                    a,
                    names.GetValueOrDefault(a.MemberId, "Unknown member"),
                    record?.Description ?? "Membership charge",
                    record?.Amount ?? 0m,
                    record?.PaymentStatus ?? BillingPaymentStatus.Pending);
            }).ToList();
        }

        public static Task<int> CountPendingAsync(WellnessCenterContext db) =>
            db.BillingAdjustments.CountAsync(a => a.Status == AdjustmentStatus.Pending);

        private static async Task<AdjustmentResult?> SaveAsync(WellnessCenterContext db)
        {
            try
            {
                await db.SaveChangesAsync();
                return null;
            }
            catch (DbUpdateConcurrencyException)
            {
                return new AdjustmentResult(AdjustmentOutcome.Conflict,
                    "The charge or request was changed by someone else. Reload and check its current state before trying again.");
            }
        }
    }
}
