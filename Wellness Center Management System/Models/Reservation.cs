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

        public void BookSession()
        {
            // Logic to book a session for the member, ensuring that the session is available and not overbooked.
        }

        public void CancelReservation() => Status = ReservationStatus.Cancelled;    

        public void PromoteWaitlist()
        {
            // Logic to promote a waitlisted member to a confirmed reservation if a spot becomes available.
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
