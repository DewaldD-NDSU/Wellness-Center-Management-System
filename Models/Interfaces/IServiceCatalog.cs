namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IServiceCatalog
    {
        int ServiceId { get; set; }
        string ServiceName { get; set; }
        string Description { get; set; }
        decimal Price { get; set; }
        int AgeMin { get; set; }
        int AgeMax { get; set; }
        int PrerequisiteTier { get; set; }
        bool IsAvailable { get; set; }

        void AddService();
        void UpdateServiceDetails(string serviceName, string description, decimal price, int ageMin, int ageMax, int prerequisiteTier);
        bool FilterByEligibility(int age, int memberTier);
        void ToggleAvailability();
    }
}
