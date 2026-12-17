using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    public class Member : User
    {
        [Required]
        public MemberMembershipStatus MembershipStatus { get; set; } = MemberMembershipStatus.Active;

        // Set on the guardian and every dependent. The guardian is whoever Household.PrimaryGuardianId points to.
        public int? LinkedHouseholdId { get; set; }

        // Null means no plan of their own; a household dependent then uses the guardian's plan for eligibility.
        public int? MembershipPlanId { get; set; }

        public MembershipPlan? MembershipPlan { get; set; }

        // When the current contract term began. Moves forward by the length of any hold, so a hold pauses the term.
        [DataType(DataType.Date)]
        public DateTime? ContractStartDate { get; set; }

        // Accounts created before this was collected hold DateTime.MinValue; see AgeHelper.HasDateOfBirth.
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
        Inactive, // Also set when a member deactivates their own account.
        Holding
    }
}
