using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IMaintenanceTicket
    {
        int TicketId { get; set; }
        int? EquipmentId { get; set; }
        int ReportedByStaffId { get; set; }
        string Location { get; set; }
        string IssueDescription { get; set; }
        int? AssignedTechnicianId { get; set; }
        MaintenancePriority Priority { get; set; }
        MaintenanceTicketStatus Status { get; set; }
        DateTime DateReported { get; set; }

        void CreateTicket(int? EquipmentId, int ReportedByStaffId, string Location, string IssueDescription,
            int? assignedTechnicianId, MaintenancePriority Priority, MaintenanceTicketStatus Status, DateTime DateReported);
        void AssignTechnician(int staffId);
        void UpdateStatus(MaintenanceTicketStatus status);
        void FlagOutOfOrder();
    }
}
