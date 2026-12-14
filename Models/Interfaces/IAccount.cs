using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IAccount
    {
        int MemberId { get; set; }
        string Name { get; set; }
        string Email { get; set; }
        string? Phone { get; set; }
        string? AccessCardId { get; set; }
        MemberMembershipStatus MembershipStatus { get; set; }
        int? LinkedHouseholdId { get; set; }
        DateTime CreatedAt { get; set; }

        void CreateAccount(string name, string email, string? phone = null, string? accessCardId = null);
        void UpdateProfile(string name, string email, string? phone = null, string? accessCardId = null);
        void CheckIn();
        void DeactivateAccount();
        void RequestCancellation();
    }
}
