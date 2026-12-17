using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IPlan
    {
        int PlanId { get; set; }
        string PlanName { get; set; }
        int TierLevel { get; set; }
        decimal Price { get; set; }
        PlanBillingFrequency BillingFrequency { get; set; }
        List<string> IncludedBenefits { get; set; }
        bool ActiveStatus { get; set; }

        void CreatePlan(string planName, int tierLevel, decimal price, PlanBillingFrequency billingFrequency);
        void UpdatePricing(decimal price);
        bool CheckEntitlement(string benefit);
        void DeactivatePlan();
    }
}
