using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class Reservation : IReservation
    {
        [Key]
        public int ReservationId { get; set; }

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
        }

        public void CancelReservation()
        {
            Status = ReservationStatus.Cancelled;
        }

        public void PromoteWaitlist()
        {
        }
    }

    public enum ReservationStatus
    {
        Confirmed,
        Waitlisted,
        Cancelled
    }
}
