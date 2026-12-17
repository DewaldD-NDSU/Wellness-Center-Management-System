using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class MembershipPlan : IPlan
    {
        [Key]
        public int PlanId { get; set; }

        [Required]
        [StringLength(50, MinimumLength = 2)]
        public string PlanName { get; set; } = string.Empty;

        [StringLength(500)]
        public string? Description { get; set; }

        // Higher tiers unlock more services; compared against ServiceCatalog.PrerequisiteTier.
        [Range(1, int.MaxValue)]
        public int TierLevel { get; set; }

        [Range(typeof(decimal), "0.01", "1000000")]
        public decimal Price { get; set; }

        [Required]
        public PlanBillingFrequency BillingFrequency { get; set; } = PlanBillingFrequency.Monthly;

        public List<string> IncludedBenefits { get; set; } = new();

        public bool ActiveStatus { get; set; } = true;

        // The contract term: how many months a member agrees to stay. Leaving or downsizing earlier needs approval.
        [Range(0, 60)]
        public int MinimumCommitmentMonths { get; set; }

        //Constructor to initialize a new membership plan with required properties.
        public void CreatePlan(string planName, int tierLevel, decimal price, PlanBillingFrequency billingFrequency)
        {
            PlanName = planName;
            TierLevel = tierLevel;
            Price = price;
            BillingFrequency = billingFrequency;
        }

        public void UpdatePricing(decimal price)
        {
            if (price <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(price), "Price must be greater than zero.");
            }

            Price = price;
        }

        public void CheckEntitlement(string benefit)
        {
            if (!IncludedBenefits.Contains(benefit))
            {
                throw new InvalidOperationException("Benefit not included in the plan.");
            }
        }

        public void DeactivatePlan() => ActiveStatus = false;
    }

    public enum PlanBillingFrequency
    {
        Weekly,
        Monthly,
        Quarterly,
        Annually
    }
}
