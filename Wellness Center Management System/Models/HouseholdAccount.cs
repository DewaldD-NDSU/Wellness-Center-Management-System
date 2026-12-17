using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    // A shared login for a household, separate from the guardian's own Member account.
    public class HouseholdAccount : User
    {
        [Range(1, int.MaxValue)]
        public int HouseholdId { get; set; }

        [Range(1, int.MaxValue)]
        public int PrimaryGuardianId { get; set; }

        [Required]
        public HouseholdAccountStatus AccountStatus { get; set; } = HouseholdAccountStatus.Active;



        public void UpdateGuardian(int guardianId) => PrimaryGuardianId = guardianId;

        public void DeactivateHousehold() => AccountStatus = HouseholdAccountStatus.Inactive;

        public override void DeactivateAccount() => DeactivateHousehold();
    }

    public enum HouseholdAccountStatus
    {
        Active,
        Inactive,
        Suspended
    }
}
