using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class MemberAccount : IAccount
    {
        [Key]
        public int MemberId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string Name { get; set; } = string.Empty;

        [Required]
        [EmailAddress]
        [StringLength(254)]
        public string Email { get; set; } = string.Empty;

        [Phone]
        [StringLength(20)]
        public string? Phone { get; set; }

        [StringLength(50)]
        public string? AccessCardId { get; set; }

        [Required]
        public MemberMembershipStatus MembershipStatus { get; set; } = MemberMembershipStatus.Active;

        public int? LinkedHouseholdId { get; set; }

        [Required]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public void CreateAccount(string name, string email, string? phone = null, string? accessCardId = null)
        {
            Name = name;
            Email = email;
            Phone = phone;
            AccessCardId = accessCardId;
            MembershipStatus = MemberMembershipStatus.Active;
            CreatedAt = DateTime.UtcNow;
        }

        public void UpdateProfile(string name, string email, string? phone = null, string? accessCardId = null)
        {
            Name = name;
            Email = email;
            Phone = phone;
            AccessCardId = accessCardId;
        }

        public void CheckIn()
        {
            //Logic to record the check-in time and update any relevant attendance records.
        }

        public void DeactivateAccount() => MembershipStatus = MemberMembershipStatus.Inactive;

        public void RequestCancellation()
        {
            //Logic to handle membership cancellation requests, including any necessary notifications or confirmations.
        }
    }

    public enum MemberMembershipStatus
    {
        Active,
        Inactive,
        Holding
    }
}
