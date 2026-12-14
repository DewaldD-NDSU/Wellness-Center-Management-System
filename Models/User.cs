using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class User : IUser
    {
        public IAccount? Account { get; set; }
    }
}
