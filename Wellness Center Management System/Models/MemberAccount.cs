using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    public class Member : User
    {
        [Required]
        public MemberMembershipStatus MembershipStatus { get; set; } = MemberMembershipStatus.Active;

        public int? LinkedHouseholdId { get; set; }

        public int? MembershipPlanId { get; set; }

        public MembershipPlan? MembershipPlan { get; set; }

        [Required]
        [DataType(DataType.Date)]
        public DateTime DateOfBirth { get; set; }

        public void RequestCancellation()
        {
            // Logic to handle membership cancellation requests, including any necessary notifications or confirmations.
        }
    }

    public enum MemberMembershipStatus
    {
        Active,
        Inactive,
        Holding
    }
}
