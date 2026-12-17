namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IHousehold
    {
        int HouseholdId { get; set; }
        int PrimaryGuardianId { get; set; }
        string Address { get; set; }
        string EmergencyContactName { get; set; }
        string EmergencyContactPhone { get; set; }
        List<int> DependentMemberIds { get; set; }

        void AddDependent(int dependentId);
        void RemoveDependent(int dependentId);
        void UpdateEmergencyContact(string name, string phone);
        IReadOnlyList<int> GetHouseholdRoster();
    }
}
