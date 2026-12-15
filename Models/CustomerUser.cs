
using Microsoft.AspNetCore.Identity;

namespace Wellness_Center_Management_System.Models
{
    public class CustomerUser : IdentityUser
    {
        public string FirstName { get; set; } = string.Empty;

        public string LastName { get; set; } = string.Empty;
    }
}
