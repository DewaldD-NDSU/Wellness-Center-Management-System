using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class HouseholdAccount : MemberAccount, IHouseholdAccount
    {
        [Range(1, int.MaxValue)]
        public int HouseholdId { get; set; }

        [Range(1, int.MaxValue)]
        public int PrimaryGuardianId { get; set; }
    }
}
