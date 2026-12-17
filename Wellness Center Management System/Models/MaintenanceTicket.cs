using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models.Interfaces;

namespace Wellness_Center_Management_System.Models
{
    public class MaintenanceTicket : IMaintenanceTicket
    {
        [Key]
        public int TicketId { get; set; }

        // Empty for facility hazards that aren't tied to a piece of equipment (the Location is still required).
        [Range(1, int.MaxValue)]
        public int? EquipmentId { get; set; }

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

        // True while this ticket is what keeps its equipment out of service.
        public bool TakenOutOfService { get; set; }

        public DateTime? DateResolved { get; set; }

        [StringLength(1000)]
        public string? ResolutionNotes { get; set; }

        //Constructor to initialize a new maintenance ticket with required properties.
        public void CreateTicket(int? EquipmentId, int ReportedByStaffId, string Location, string IssueDescription, 
            int? assignedTechnicianId, MaintenancePriority Priority, MaintenanceTicketStatus Status, DateTime DateReported)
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

    // The numeric values are stored, so new statuses are only ever added at the end.
    public enum MaintenanceTicketStatus
    {
        Open,
        InProgress,
        // Repair approved and the ticket closed.
        Resolved,
        // The equipment is out of service while the issue is worked.
        OutOfOrder,
        // The technician finished the repair and a manager still has to approve it.
        PendingApproval,
        // Closed because the equipment can't be repaired; it stays out of service or is retired.
        Unrepairable
    }
}
