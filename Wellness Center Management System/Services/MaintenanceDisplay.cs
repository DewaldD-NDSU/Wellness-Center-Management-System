using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    // Badge styling shared by the maintenance pages.
    public static class MaintenanceDisplay
    {
        public static string StatusClass(MaintenanceTicketStatus status) => status switch
        {
            MaintenanceTicketStatus.Open => "bg-primary",
            MaintenanceTicketStatus.InProgress => "bg-info text-dark",
            MaintenanceTicketStatus.OutOfOrder => "bg-danger",
            MaintenanceTicketStatus.PendingApproval => "bg-warning text-dark",
            MaintenanceTicketStatus.Resolved => "bg-success",
            _ => "bg-dark"
        };

        public static string PriorityClass(MaintenancePriority priority) => priority switch
        {
            MaintenancePriority.Urgent => "bg-danger",
            MaintenancePriority.High => "bg-warning text-dark",
            MaintenancePriority.Normal => "bg-secondary",
            _ => "bg-light text-dark border"
        };

        public static string EquipmentStatusClass(EquipmentStatus status) => status switch
        {
            EquipmentStatus.Available => "bg-success",
            EquipmentStatus.OutOfOrder => "bg-danger",
            _ => "bg-dark"
        };

        public static string EquipmentStatusName(EquipmentStatus status) =>
            status == EquipmentStatus.OutOfOrder ? "Out of order" : status.ToString();
    }
}
