using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IHouseholdAccount : IAccount
    {
        int HouseholdId { get; set; }
        int PrimaryGuardianId { get; set; }
    }
}
