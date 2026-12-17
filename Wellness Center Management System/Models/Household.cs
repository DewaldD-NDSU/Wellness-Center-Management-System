using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class Household : IHousehold
    {
        [Key]
        public int HouseholdId { get; set; }

        [Required]
        [Range(1, int.MaxValue)]
        public int PrimaryGuardianId { get; set; }

        [Required]
        [StringLength(200, MinimumLength = 5)]
        public string Address { get; set; } = string.Empty;

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string EmergencyContactName { get; set; } = string.Empty;

        [Required]
        [Phone]
        [StringLength(20)]
        public string EmergencyContactPhone { get; set; } = string.Empty;

        // Stored as JSON in a single column. Member.LinkedHouseholdId is what the pages query;
        // this list is kept in step with it when dependents are added.
        public List<int> DependentMemberIds { get; set; } = new();

        public void AddDependent(int dependentId)
        {
            if (dependentId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(dependentId), "Dependent ID must be positive.");
            }

            DependentMemberIds.Add(dependentId);
        }

        public void RemoveDependent(int dependentId)
        {
            DependentMemberIds.Remove(dependentId);
        }

        public void UpdateEmergencyContact(string name, string phone)
        {
            EmergencyContactName = name;
            EmergencyContactPhone = phone;
        }

        // Everyone in the household: the primary guardian first, then the dependents.
        public IReadOnlyList<int> GetHouseholdRoster() =>
            DependentMemberIds.Where(id => id != PrimaryGuardianId).Distinct().Prepend(PrimaryGuardianId).ToList();
    }
}
