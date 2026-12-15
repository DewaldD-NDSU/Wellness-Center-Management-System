namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IUser
    {
        int UserId { get; set; }
        string Name { get; set; }
        string Email { get; set; }
        string? Phone { get; set; }
        string? AccessCardId { get; set; }
        DateTime CreatedAt { get; set; }

        void CreateAccount(string name, string email, string? phone = null, string? accessCardId = null);
        void UpdateProfile(string name, string email, string? phone = null, string? accessCardId = null);
        void CheckIn();
        void DeactivateAccount();
    }
}
