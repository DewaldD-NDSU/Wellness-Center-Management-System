
using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class ServiceCatalog : IServiceCatalog
    {
        [Key]
        public int ServiceId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string ServiceName { get; set; } = string.Empty;

        [Required]
        [StringLength(500, MinimumLength = 2)]
        public string Description { get; set; } = string.Empty;

        [StringLength(500)]
        public string? ProviderQualifications { get; set; }

        [Range(typeof(decimal), "0", "1000000")]
        public decimal Price { get; set; }

        // Inclusive age range.
        [Range(0, 120)]
        public int AgeMin { get; set; }

        [Range(0, 120)]
        public int AgeMax { get; set; }

        // Minimum MembershipPlan.TierLevel needed; 0 means any member.
        [Range(0, int.MaxValue)]
        public int PrerequisiteTier { get; set; }

        public bool IsAvailable { get; set; } = true;

        public void AddService(
            string serviceName,
            string description,
            decimal price,
            int ageMin,
            int ageMax,
            int prerequisiteTier)
        {
            ServiceName = serviceName;
            Description = description;
            Price = price;
            AgeMin = ageMin;
            AgeMax = ageMax;
            PrerequisiteTier = prerequisiteTier;
        }

        // Single source of truth for whether someone may register; the pages use it on the server before booking.
        public bool FilterByEligibility(int age, int memberTier) =>
            IsAvailable &&
            age >= AgeMin &&
            age <= AgeMax &&
            memberTier >= PrerequisiteTier;

        public void ToggleAvailability() =>
            IsAvailable = !IsAvailable;
    }
}
