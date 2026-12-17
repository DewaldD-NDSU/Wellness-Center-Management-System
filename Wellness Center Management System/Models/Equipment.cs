using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    public enum EquipmentStatus
    {
        Available,
        // Taken out of service by an open maintenance ticket; it comes back only when a repair is approved.
        OutOfOrder,
        // Permanently removed from service.
        Retired
    }

    // A piece of equipment (or fixture) that maintenance tickets can be filed against.
    public class Equipment
    {
        [Key]
        public int EquipmentId { get; set; }

        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string Name { get; set; } = string.Empty;

        // Matches the room names used by program sessions (for example "Studio A" or "Pool").
        [Required]
        [StringLength(100, MinimumLength = 2)]
        public string Location { get; set; } = string.Empty;

        [StringLength(50)]
        public string Category { get; set; } = string.Empty;

        public EquipmentStatus Status { get; set; } = EquipmentStatus.Available;

        // When true, program sessions in this location can't be reserved while this equipment is out of order.
        public bool ClosesLocationWhenUnavailable { get; set; }

        public DateTime StatusChangedAt { get; set; } = DateTime.UtcNow;
    }

    public enum MaintenanceEventType
    {
        Submitted,
        Assigned,
        StatusChanged,
        RepairCompleted,
        RepairApproved,
        RepairRejected,
        MarkedUnrepairable,
        EquipmentOutOfService,
        EquipmentReturned,
        EquipmentRetired,
        EquipmentAdded,
        EquipmentUpdated
    }

    // The maintenance history: one row for every change to a ticket or to a piece of equipment.
    public class MaintenanceEvent
    {
        [Key]
        public int EventId { get; set; }

        public int? TicketId { get; set; }

        public int? EquipmentId { get; set; }

        public int? ActorId { get; set; }

        // Copied when the event happens so the history still reads correctly if the person's record changes later.
        [StringLength(100)]
        public string ActorName { get; set; } = string.Empty;

        public MaintenanceEventType Type { get; set; }

        [Required]
        [StringLength(600)]
        public string Summary { get; set; } = string.Empty;

        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}
