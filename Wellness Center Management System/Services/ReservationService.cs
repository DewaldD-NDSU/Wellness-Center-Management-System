using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public enum CancelOutcome
    {
        Cancelled,
        NotFound,
        NotAllowed,
        NotActive,
        AlreadyStarted
    }

    // PromotedFromWaitlist is true when a freed spot was given to the next person in line.
    public readonly record struct CancelResult(CancelOutcome Outcome, bool WasWaitlisted = false, bool PromotedFromWaitlist = false);

    public static class ReservationService
    {
        // Cancels a reservation for the acting user or, when they are the primary guardian, for one of their dependents.
        // The reservation, the session's ReservedCount and any waitlist promotion are saved together in one transaction.
        public static async Task<CancelResult> CancelAsync(WellnessCenterContext db, int reservationId, int actingUserId)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();

            var reservation = await db.Reservations.FirstOrDefaultAsync(r => r.ReservationId == reservationId);
            if (reservation is null)
            {
                return new CancelResult(CancelOutcome.NotFound);
            }

            // Ownership is decided here from the database, never from what the browser says.
            if (!await CanManageAsync(db, actingUserId, reservation.MemberId))
            {
                return new CancelResult(CancelOutcome.NotAllowed);
            }

            if (reservation.Status != ReservationStatus.Confirmed && reservation.Status != ReservationStatus.Waitlisted)
            {
                return new CancelResult(CancelOutcome.NotActive);
            }

            var session = await db.ProgramSessions.FirstOrDefaultAsync(s => s.SessionId == reservation.ProgramSessionId);
            if (session is null || session.StartTime <= DateTime.Now)
            {
                return new CancelResult(CancelOutcome.AlreadyStarted);
            }

            var wasWaitlisted = reservation.Status == ReservationStatus.Waitlisted;
            reservation.CancelReservation();

            Reservation? promotedReservation = null;
            if (!wasWaitlisted)
            {
                // Only confirmed reservations count toward capacity; waitlisted ones never did.
                session.ReservedCount = Math.Max(0, session.ReservedCount - 1);
                promotedReservation = await PromoteNextOnWaitlistAsync(db, session);
            }

            // Notifications are saved with the change they describe.
            await NotificationEvents.QueueReservationCancelledAsync(db, reservation, session, wasWaitlisted);
            if (promotedReservation is not null)
            {
                await NotificationEvents.QueueWaitlistPromotedAsync(db, promotedReservation, session);
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            return new CancelResult(CancelOutcome.Cancelled, wasWaitlisted, promotedReservation is not null);
        }

        // A user can manage their own reservations, and the primary guardian can manage their household's dependents.
        public static async Task<bool> CanManageAsync(WellnessCenterContext db, int actingUserId, int memberId)
        {
            if (memberId == actingUserId)
            {
                return true;
            }

            var householdId = await db.Members
                .Where(m => m.UserId == memberId)
                .Select(m => m.LinkedHouseholdId)
                .FirstOrDefaultAsync();

            return householdId is int id &&
                   await db.Households.AnyAsync(h => h.HouseholdId == id && h.PrimaryGuardianId == actingUserId);
        }

        // First come, first served by when they joined the waitlist; members who are no longer active, or whose
        // required waivers have lapsed since they joined, are skipped. Also used when a session's capacity is raised.
        public static async Task<Reservation?> PromoteNextOnWaitlistAsync(WellnessCenterContext db, ProgramSession session)
        {
            if (!session.CheckCapacity() || await MaintenanceService.IsLocationClosedAsync(db, session.RoomLocation))
            {
                return null;
            }

            var candidates = await (
                from r in db.Reservations
                join m in db.Members on r.MemberId equals m.UserId
                where r.ProgramSessionId == session.SessionId
                    && r.Status == ReservationStatus.Waitlisted
                    && m.MembershipStatus == MemberMembershipStatus.Active
                orderby r.ReservationDate, r.ReservationId
                select r
            ).ToListAsync();

            if (candidates.Count == 0)
            {
                return null;
            }

            var checks = await PolicyService.CheckParticipationAsync(db, candidates.Select(c => c.MemberId).Distinct().ToList());
            var next = candidates.FirstOrDefault(c => checks.GetValueOrDefault(c.MemberId, ParticipationCheck.Clear).Allowed);
            if (next is null)
            {
                return null;
            }

            next.Status = ReservationStatus.Confirmed;
            session.ReservedCount++;
            return next;
        }
    }
}
