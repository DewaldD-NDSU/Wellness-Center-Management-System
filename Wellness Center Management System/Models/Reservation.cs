using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class Reservation : IReservation
    {
        [Key]
        public int ReservationId { get; set; }

        // The person attending. For a dependent booked by their guardian this is the dependent's id, not the guardian's.
        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Range(1, int.MaxValue)]
        public int ProgramSessionId { get; set; }

        [Required]
        public DateTime ReservationDate { get; set; } = DateTime.UtcNow;

        [Required]
        public ReservationStatus Status { get; set; } = ReservationStatus.Confirmed;

        // Takes a spot when the session has one (and counts it), otherwise joins the waitlist, which never counts toward capacity.
        public void BookSession(ProgramSession session)
        {
            ArgumentNullException.ThrowIfNull(session);

            ProgramSessionId = session.SessionId;
            ReservationDate = DateTime.UtcNow;

            if (session.CheckCapacity())
            {
                Status = ReservationStatus.Confirmed;
                session.ReservedCount++;
            }
            else
            {
                Status = ReservationStatus.Waitlisted;
            }
        }

        public void CancelReservation() => Status = ReservationStatus.Cancelled;

        // Moves a waitlisted reservation into a freed spot. Returns false when it isn't waitlisted or the session is still full.
        public bool PromoteWaitlist(ProgramSession session)
        {
            ArgumentNullException.ThrowIfNull(session);

            if (Status != ReservationStatus.Waitlisted || !session.CheckCapacity())
            {
                return false;
            }

            Status = ReservationStatus.Confirmed;
            session.ReservedCount++;
            return true;
        }
    }

    public enum ReservationStatus
    {
        Confirmed,
        Waitlisted,
        Cancelled,
        // Set automatically once the session has ended (see ReservationExpiryService); appended last so stored values don't change.
        Expired
    }
}
