using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IReservation
    {
        int ReservationId { get; set; }
        int MemberId { get; set; }
        int ProgramSessionId { get; set; }
        DateTime ReservationDate { get; set; }
        ReservationStatus Status { get; set; }

        void BookSession(ProgramSession session);
        void CancelReservation();
        bool PromoteWaitlist(ProgramSession session);
    }
}
