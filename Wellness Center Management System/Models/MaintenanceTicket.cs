using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class MaintenanceTicket : IMaintenanceTicket
    {
        [Key]
        public int TicketId { get; set; }

        [Range(1, int.MaxValue)]
        public int EquipmentId { get; set; }

        [Range(1, int.MaxValue)]
        public int ReportedByStaffId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string Location { get; set; } = string.Empty;

        [Required]
        [StringLength(1000, MinimumLength = 5)]
        public string IssueDescription { get; set; } = string.Empty;

        [Range(1, int.MaxValue)]
        public int? AssignedTechnicianId { get; set; }

        [Required]
        public MaintenancePriority Priority { get; set; } = MaintenancePriority.Normal;

        [Required]
        public MaintenanceTicketStatus Status { get; set; } = MaintenanceTicketStatus.Open;

        [Required]
        public DateTime DateReported { get; set; } = DateTime.UtcNow;

        //Constructor to initialize a new maintenance ticket with required properties.
        public void CreateTicket(int EquipmentId, int ReportedByStaffId, string Location, string IssueDescription, 
            int assignedTechnicianId, MaintenancePriority Priority, MaintenanceTicketStatus Status, DateTime DateReported)
        {
            this.EquipmentId = EquipmentId;
            this.ReportedByStaffId = ReportedByStaffId;
            this.Location = Location;
            this.IssueDescription = IssueDescription;
            this.AssignedTechnicianId = assignedTechnicianId;
            this.Priority = Priority;
            this.Status = Status;
            this.DateReported = DateReported;
        }

        public void AssignTechnician(int staffId)
        {
            if (staffId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(staffId), "Staff ID must be positive.");
            }

            AssignedTechnicianId = staffId;
        }

        public void UpdateStatus(MaintenanceTicketStatus status) => Status = status;
        public void FlagOutOfOrder() => Status = MaintenanceTicketStatus.OutOfOrder;
    }

    public enum MaintenancePriority
    {
        Low,
        Normal,
        High,
        Urgent
    }

    public enum MaintenanceTicketStatus
    {
        Open,
        InProgress,
        Resolved,
        OutOfOrder
    }
}
