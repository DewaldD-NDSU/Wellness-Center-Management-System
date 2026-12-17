using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Wellness_Center_Management_System.Models
{
    // A member's request to put their membership on hold, cancel it, or move to another plan.
    // Rows are kept after they finish, so the table doubles as the audit trail of who asked, who approved, and when.
    public class MembershipRequest
    {
        [Key]
        public int RequestId { get; set; }

        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Required]
        public MembershipRequestType Type { get; set; }

        [Required]
        public MembershipRequestStatus Status { get; set; } = MembershipRequestStatus.Pending;

        [StringLength(500)]
        public string? Reason { get; set; }

        // A calendar date in local time: when the hold starts, the cancellation takes effect, or the new plan begins.
        [DataType(DataType.Date)]
        public DateTime EffectiveDate { get; set; }

        // Holds only: the day the membership resumes.
        [DataType(DataType.Date)]
        public DateTime? EndDate { get; set; }

        // Plan changes only. The plans and prices are copied so the record still reads correctly if prices change later.
        public int? FromPlanId { get; set; }

        public int? ToPlanId { get; set; }

        [Column(TypeName = "decimal(18, 2)")]
        public decimal MonthlyPriceBefore { get; set; }

        [Column(TypeName = "decimal(18, 2)")]
        public decimal MonthlyPriceAfter { get; set; }

        // Cancellations inside the contract term: charged as a pending billing record when the cancellation takes effect.
        [Column(TypeName = "decimal(18, 2)")]
        public decimal EarlyTerminationFee { get; set; }

        // Upgrades: the extra owed for the rest of the current billing period, charged when the change takes effect.
        [Column(TypeName = "decimal(18, 2)")]
        public decimal ProrationCharge { get; set; }

        public bool NeededApproval { get; set; }

        // Why the policy asked for a manager, shown to the manager and kept for the audit.
        [StringLength(500)]
        public string? ApprovalReasons { get; set; }

        public DateTime RequestedAt { get; set; } = DateTime.UtcNow;

        // Null for a request that policy approved automatically.
        public int? DecidedById { get; set; }

        [StringLength(100)]
        public string? DecidedByName { get; set; }

        public DateTime? DecidedAt { get; set; }

        [StringLength(500)]
        public string? DecisionNote { get; set; }

        // When the change was applied to the membership.
        public DateTime? AppliedAt { get; set; }

        [StringLength(500)]
        public string? ResultNote { get; set; }

        // Stops two people (or the background sweep and a page) from applying or deciding the same request twice.
        [Timestamp]
        public byte[]? RowVersion { get; set; }

        [NotMapped]
        public int HoldDays => Type == MembershipRequestType.Hold && EndDate is DateTime end
            ? Math.Max(0, (end.Date - EffectiveDate.Date).Days)
            : 0;

        // Still waiting on a decision, waiting for its date, or (for a hold) in progress.
        [NotMapped]
        public bool IsOpen => Status is MembershipRequestStatus.Pending or MembershipRequestStatus.Approved or MembershipRequestStatus.InEffect;
    }

    public enum MembershipRequestType
    {
        Hold,
        Cancellation,
        PlanChange
    }

    public enum MembershipRequestStatus
    {
        // Waiting for a manager.
        Pending,
        // Approved; takes effect on its effective date.
        Approved,
        // A hold that is under way.
        InEffect,
        Completed,
        Rejected,
        Withdrawn
    }
}
