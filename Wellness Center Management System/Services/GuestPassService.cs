using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services.Payments;

namespace Wellness_Center_Management_System.Services
{
    public enum GuestPassOutcome
    {
        // The pass is paid for and active.
        Issued,
        // The pass was saved but the card was declined; it can be paid for again.
        PaymentDeclined,
        NotAllowed,
        Invalid,
        NotFound
    }

    public sealed record GuestPassRequest(
        string Name, string Email, string? Phone, DateTime? DateOfBirth, DateTime VisitDate, bool WaiverAccepted, string SignatureName);

    public sealed record GuestPassResult(GuestPassOutcome Outcome, string Message, GuestDayPass? Pass = null)
    {
        public bool Succeeded => Outcome == GuestPassOutcome.Issued;
    }

    // Who the pass is for, whether it can be issued, and what happens when the fee is paid or refunded. A guest doesn't need a
    // membership, but the person registering the pass (the guest themselves or a member sponsoring them) needs an account.
    public static class GuestPassService
    {
        public const string WaiverType = "Guest Day Pass Waiver";
        public const string WaiverVersion = "1.0";

        public const string WaiverText =
            "I understand that using the Wellness Center's equipment, classes and facilities involves a risk of injury. " +
            "I take part voluntarily and at my own risk, I'm in good enough health to exercise, and I'll follow the posted " +
            "rules and the instructions of staff. I release the Wellness Center and its staff from claims arising from " +
            "ordinary participation, except where the law doesn't allow that. My pass is valid only on the date shown, " +
            "only for me, and can be cancelled if I break the rules.";

        // Passes that were never used or finished paying for by their visit date are closed so they stop counting toward the limits.
        public static async Task ExpireStaleAsync(WellnessCenterContext db)
        {
            var today = DateTime.Today;
            var stale = await db.GuestDayPasses
                .Where(p => p.VisitDate < today && (p.PassStatus == GuestDayPassStatus.Active || p.PassStatus == GuestDayPassStatus.Pending))
                .ToListAsync();
            if (stale.Count == 0)
            {
                return;
            }

            foreach (var pass in stale)
            {
                pass.PassStatus = GuestDayPassStatus.Expired;
            }

            await db.SaveChangesAsync();
        }

        public static string NormalizeCode(string? code) => (code ?? string.Empty).Trim().ToUpperInvariant();

        public static Task<GuestDayPass?> FindByCodeAsync(WellnessCenterContext db, string? code)
        {
            var normalized = NormalizeCode(code);
            return db.GuestDayPasses.FirstOrDefaultAsync(p => p.PassCode == normalized);
        }

        public static Task<List<GuestDayPass>> GetPassesForAccountAsync(WellnessCenterContext db, int memberId) =>
            db.GuestDayPasses.AsNoTracking()
                .Where(p => p.MemberId == memberId)
                .OrderByDescending(p => p.VisitDate).ThenByDescending(p => p.GuestDayPassId)
                .Take(20)
                .ToListAsync();

        // Today's passes, for the desk.
        public static Task<List<GuestDayPass>> GetTodaysPassesAsync(WellnessCenterContext db)
        {
            var today = DateTime.Today;
            var tomorrow = today.AddDays(1);
            return db.GuestDayPasses.AsNoTracking()
                .Where(p => p.VisitDate >= today && p.VisitDate < tomorrow && p.PassStatus != GuestDayPassStatus.Cancelled)
                .OrderBy(p => p.GuestName)
                .ToListAsync();
        }

        // Everything that must be true before a pass is issued. Returns the first problem, or null.
        public static async Task<string?> CheckEligibilityAsync(WellnessCenterContext db, GuestPassRequest request)
        {
            var name = request.Name?.Trim() ?? string.Empty;
            if (name.Length < 2 || name.Length > 100)
            {
                return "Enter the guest's full name.";
            }

            var email = request.Email?.Trim() ?? string.Empty;
            if (email.Length == 0 || email.Length > 254 || !new EmailAddressAttribute().IsValid(email))
            {
                return "Enter a valid email address for the guest.";
            }

            if (!string.IsNullOrWhiteSpace(request.Phone) && (request.Phone.Trim().Length > 20 || !new PhoneAttribute().IsValid(request.Phone)))
            {
                return "Enter a valid phone number or leave it blank.";
            }

            var minAge = FacilityRules.Int(SettingCatalog.GuestMinAge);
            if (request.DateOfBirth is not DateTime dob || !AgeHelper.HasDateOfBirth(dob) || dob.Date > DateTime.Today)
            {
                return "Enter the guest's date of birth.";
            }

            if (AgeHelper.CalculateAge(dob) < minAge)
            {
                return $"Guests must be {minAge} or older.";
            }

            if (request.VisitDate.Date < DateTime.Today)
            {
                return "Choose today or a later visit date.";
            }

            var limits = await FacilityService.CheckGuestVisitAsync(db, email, request.VisitDate);
            if (!limits.Allowed)
            {
                return limits.Reason ?? "Guest passes aren't available for that date.";
            }

            var normalized = email.ToLower();
            var activeMember = await db.Members.AsNoTracking()
                .AnyAsync(m => m.Email.ToLower() == normalized && m.MembershipStatus == MemberMembershipStatus.Active);
            if (activeMember)
            {
                return "That email belongs to an active member, who can check in with their own card, key fob or digital ID.";
            }

            var date = request.VisitDate.Date;
            var next = date.AddDays(1);
            var duplicate = await db.GuestDayPasses.AsNoTracking().AnyAsync(p =>
                p.Email.ToLower() == normalized && p.VisitDate >= date && p.VisitDate < next
                && (p.PassStatus == GuestDayPassStatus.Active || p.PassStatus == GuestDayPassStatus.Pending));
            if (duplicate)
            {
                return "This guest already has a pass for that date.";
            }

            if (!request.WaiverAccepted)
            {
                return "The guest must accept the waiver.";
            }

            if (!string.Equals(request.SignatureName?.Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                return "Type the guest's full name exactly as entered above to sign the waiver.";
            }

            return null;
        }

        // Issues a pass and charges the fee. The card details are tokenized first and never kept. A declined card still leaves the
        // pass saved (unpaid) so it can be paid for again.
        public static async Task<GuestPassResult> RegisterAndPayAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int accountId, int? staffId, GuestPassRequest request, CardDetails? card)
        {
            var denied = await CheckSellerAsync(db, accountId, staffId);
            if (denied is not null)
            {
                return denied;
            }

            await ExpireStaleAsync(db);
            var problem = await CheckEligibilityAsync(db, request);
            if (problem is not null)
            {
                return new GuestPassResult(GuestPassOutcome.Invalid, problem);
            }

            var price = FacilityRules.Decimal(SettingCatalog.GuestPrice);
            TokenizeResult? token = null;
            if (price > 0)
            {
                if (card is null)
                {
                    return new GuestPassResult(GuestPassOutcome.Invalid, "Enter the payment card.");
                }

                token = await gateway.TokenizeAsync(card);
                if (!token.Success)
                {
                    return new GuestPassResult(GuestPassOutcome.Invalid, token.Error ?? "The card could not be read.");
                }
            }

            var pass = new GuestDayPass
            {
                GuestName = request.Name.Trim(),
                Email = request.Email.Trim(),
                Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
                DateOfBirth = request.DateOfBirth!.Value.Date,
                VisitDate = request.VisitDate.Date,
                MemberId = accountId,
                Amount = price,
                PassStatus = GuestDayPassStatus.Pending,
                PaymentStatus = BillingPaymentStatus.Pending,
                WaiverDocumentType = WaiverType,
                WaiverVersion = WaiverVersion
            };
            // A typed-name acknowledgment, not a cryptographic signature.
            pass.RecordWaiverSignature($"Typed-name acknowledgment: {request.SignatureName.Trim()}");

            if (price <= 0)
            {
                pass.PaymentStatus = BillingPaymentStatus.Paid;
                pass.ActivatePass();
            }

            await SaveWithUniqueCodeAsync(db, pass);

            if (price <= 0)
            {
                return new GuestPassResult(GuestPassOutcome.Issued, "The pass is ready. There is no fee.", pass);
            }

            var quote = new ChargeQuote(price, $"Guest day pass for {pass.GuestName} on {pass.VisitDate:MMM d, yyyy}",
                BillingChargeType.GuestPass, null, null, pass.GuestDayPassId);
            var result = await BillingService.ChargeAndRecordAsync(
                db, gateway, accountId, quote, token!.Token!, token.Brand, token.Last4, staffId, null);

            return await ToResultAsync(db, pass.GuestDayPassId, result);
        }

        // Pays again for a pass whose first payment was declined (or that was never paid for).
        public static async Task<GuestPassResult> PayAsync(
            WellnessCenterContext db, IPaymentGateway gateway, int accountId, int? staffId, int passId, CardDetails card)
        {
            var denied = await CheckSellerAsync(db, accountId, staffId);
            if (denied is not null)
            {
                return denied;
            }

            var pass = await db.GuestDayPasses.FirstOrDefaultAsync(p => p.GuestDayPassId == passId);
            if (pass is null || (staffId is null && pass.MemberId != accountId))
            {
                return new GuestPassResult(GuestPassOutcome.NotFound, "That pass wasn't found.");
            }

            if (pass.PassStatus != GuestDayPassStatus.Pending || pass.PaymentStatus == BillingPaymentStatus.Paid)
            {
                return new GuestPassResult(GuestPassOutcome.Invalid, "That pass doesn't need a payment.", pass);
            }

            if (pass.VisitDate.Date < DateTime.Today)
            {
                pass.PassStatus = GuestDayPassStatus.Expired;
                await db.SaveChangesAsync();
                return new GuestPassResult(GuestPassOutcome.Invalid, "The visit date has passed.", pass);
            }

            var token = await gateway.TokenizeAsync(card);
            if (!token.Success)
            {
                return new GuestPassResult(GuestPassOutcome.Invalid, token.Error ?? "The card could not be read.", pass);
            }

            var payer = pass.MemberId ?? accountId;
            var existing = await db.BillingRecords.AsNoTracking()
                .Where(b => b.GuestDayPassId == passId && (b.PaymentStatus == BillingPaymentStatus.Failed || b.PaymentStatus == BillingPaymentStatus.Pending))
                .OrderByDescending(b => b.TransactionId)
                .FirstOrDefaultAsync();

            var quote = existing is not null && existing.AmountDue > 0
                ? new ChargeQuote(existing.AmountDue, existing.Description ?? "Guest day pass", BillingChargeType.GuestPass, null, existing.TransactionId, passId)
                : new ChargeQuote(pass.Amount, $"Guest day pass for {pass.GuestName} on {pass.VisitDate:MMM d, yyyy}", BillingChargeType.GuestPass, null, null, passId);

            var result = await BillingService.ChargeAndRecordAsync(db, gateway, payer, quote, token.Token!, token.Brand, token.Last4, staffId, null);
            return await ToResultAsync(db, passId, result);
        }

        // Called when the fee is paid (or waived): the pass becomes usable on its visit date. Saved with the caller's changes.
        internal static async Task MarkPaidAsync(WellnessCenterContext db, int passId, BillingPaymentStatus status = BillingPaymentStatus.Paid)
        {
            var pass = await db.GuestDayPasses.FirstOrDefaultAsync(p => p.GuestDayPassId == passId);
            if (pass is null || pass.PassStatus is GuestDayPassStatus.Cancelled)
            {
                return;
            }

            pass.PaymentStatus = status;
            if (pass.PassStatus == GuestDayPassStatus.Pending && pass.WaiverSigned && pass.VisitDate.Date >= DateTime.Today)
            {
                pass.PassStatus = GuestDayPassStatus.Active;
            }
        }

        // A refunded fee cancels the pass. Saved with the caller's changes.
        internal static async Task CancelAsync(WellnessCenterContext db, int passId, BillingPaymentStatus status)
        {
            var pass = await db.GuestDayPasses.FirstOrDefaultAsync(p => p.GuestDayPassId == passId);
            if (pass is null)
            {
                return;
            }

            pass.PaymentStatus = status;
            pass.PassStatus = GuestDayPassStatus.Cancelled;
        }

        private static async Task<GuestPassResult?> CheckSellerAsync(WellnessCenterContext db, int accountId, int? staffId)
        {
            if (!await db.Members.AsNoTracking().AnyAsync(m => m.UserId == accountId))
            {
                return new GuestPassResult(GuestPassOutcome.NotAllowed, "A day pass needs a member account. Create one first, then register the pass.");
            }

            if (staffId is int id && !await CheckInService.CanStaffCheckInAsync(db, id))
            {
                return new GuestPassResult(GuestPassOutcome.NotAllowed, "Only front-desk staff and administrators can sell passes for someone else.");
            }

            return null;
        }

        private static async Task SaveWithUniqueCodeAsync(WellnessCenterContext db, GuestDayPass pass)
        {
            db.GuestDayPasses.Add(pass);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    await db.SaveChangesAsync();
                    return;
                }
                catch (DbUpdateException) when (attempt < 3)
                {
                    // Two passes drew the same code; draw another.
                    pass.PassCode = GuestDayPass.NewPassCode();
                }
            }
        }

        private static async Task<GuestPassResult> ToResultAsync(WellnessCenterContext db, int passId, PaymentResult result)
        {
            var pass = await db.GuestDayPasses.AsNoTracking().FirstAsync(p => p.GuestDayPassId == passId);
            return result.Outcome switch
            {
                PaymentOutcome.Approved => new GuestPassResult(GuestPassOutcome.Issued,
                    $"Payment approved. The pass is active for {pass.VisitDate:dddd, MMM d}.", pass),
                PaymentOutcome.Declined => new GuestPassResult(GuestPassOutcome.PaymentDeclined,
                    $"The payment was declined: {result.Message} The pass is saved and can be paid for again.", pass),
                _ => new GuestPassResult(GuestPassOutcome.Invalid, result.Message, pass)
            };
        }
    }
}
