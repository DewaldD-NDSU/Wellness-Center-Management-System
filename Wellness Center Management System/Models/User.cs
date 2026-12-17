using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class User : IUser
    {
        [Key]
        public int UserId { get; set; }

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

        // The key fob's id as read by the reader. Unique when set.
        [StringLength(50)]
        public string? KeyFobId { get; set; }

        // Never serialized into persisted component state sent to the browser.
        [System.Text.Json.Serialization.JsonIgnore]
        public string? PasswordHash { get; set; }

        [Required]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Also the TPH discriminator (see WellnessCenterContext) and the role claim. Role checks match these exact values.
        public string? UserType { get; set; } = "Member"; //Member, Household, Staff, Administrator...

        //Constructor to initialize a new user with required properties.
        public void CreateAccount(string name, string email, string? phone = null, string? accessCardId = null)
        {
            Name = name;
            Email = email;
            Phone = phone;
            AccessCardId = accessCardId;
            CreatedAt = DateTime.UtcNow;
        }

        //Method to update user profile information.
        public void UpdateProfile(string name, string email, string? phone = null, string? accessCardId = null)
        {
            Name = name;
            Email = email;
            Phone = phone;
            AccessCardId = accessCardId;
        }

        public void CheckIn()
        {
            // Logic to record check-in time and update attendance records
        }

        // Placeholder: real deactivation is done per type (Member.MembershipStatus, HouseholdAccount.AccountStatus).
        public void DeactivateAccount()
        {
            // Logic to deactivate the account
        }
    }
}
