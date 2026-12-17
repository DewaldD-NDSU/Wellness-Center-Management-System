
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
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

        // Participants under this age are youth; youth programs are booked by a guardian for a dependent, adult programs by the member.
        public const int AdultAge = 18;

        // An upper age at or above this means "no upper limit", so it is shown as "and higher" instead of as a number.
        public const int NoAgeLimit = 99;

        // Derived from the age range (not stored), so no schema change is needed.
        [NotMapped]
        public bool IsYouthProgram => AgeMax < AdultAge;

        [NotMapped]
        public string AgeRangeText => DescribeAges(AgeMin, AgeMax);

        [NotMapped]
        public string TierText => DescribeTier(PrerequisiteTier);

        // "Ages 13 and higher", "Ages 5-12", "All ages": ranges read as people say them, not as raw numbers like 13 - 99.
        public static string DescribeAges(int ageMin, int ageMax)
        {
            var noUpperLimit = ageMax >= NoAgeLimit;
            if (ageMin <= 0 && noUpperLimit)
            {
                return "All ages";
            }

            if (noUpperLimit)
            {
                return $"Ages {ageMin} and higher";
            }

            if (ageMin <= 0)
            {
                return $"Ages {ageMax} and under";
            }

            return ageMin == ageMax ? $"Age {ageMin}" : $"Ages {ageMin}\u2013{ageMax}";
        }

        public static string DescribeTier(int tier) =>
            tier <= 0 ? "Any membership" : $"Tier {tier} or higher";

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
