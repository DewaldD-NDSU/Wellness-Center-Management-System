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

        public override void DeactivateAccount() => MembershipStatus = MemberMembershipStatus.Inactive;

        // Starts a cancellation request for this member's current plan. The caller fills in dates, fees and approval,
        // then saves it. Load MembershipPlan first so the price on record is the one being cancelled.
        public MembershipRequest RequestCancellation() => new()
        {
            MemberId = UserId,
            Type = MembershipRequestType.Cancellation,
            FromPlanId = MembershipPlanId,
            MonthlyPriceBefore = MembershipPlan is null ? 0m : Services.MembershipPolicy.MonthlyEquivalent(MembershipPlan)
        };
    }

    public enum MemberMembershipStatus
    {
        Active,
        Inactive, // Also set when a member deactivates their own account.
        Holding
    }
}
