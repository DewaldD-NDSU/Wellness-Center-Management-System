using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Wellness_Center_Management_System.Models
{
    // A member's recurring membership billing agreement: how often, how much, and the tokenized card to charge.
    public class BillingSchedule
    {
        // After this many failed attempts in a row the schedule is paused until a manager fixes the payment method.
        public const int MaxFailedAttempts = 3;

        [Key]
        public int ScheduleId { get; set; }

        [Range(1, int.MaxValue)]
        public int MemberId { get; set; }

        [Range(1, int.MaxValue)]
        public int PlanId { get; set; }

        // Copied from the membership plan when the agreement is made, so later price changes don't silently change it.
        [Required]
        public PlanBillingFrequency Frequency { get; set; } = PlanBillingFrequency.Monthly;

        [Range(typeof(decimal), "0.01", "1000000")]
        [Column(TypeName = "decimal(18, 2)")]
        public decimal Amount { get; set; }

        [DataType(DataType.Date)]
        public DateTime StartDate { get; set; } = DateTime.Today;

        // A calendar date in local time; the schedule is due once this date has arrived.
        [DataType(DataType.Date)]
        public DateTime NextBillingDate { get; set; }

        [Required]
        public BillingScheduleStatus Status { get; set; } = BillingScheduleStatus.Active;

        public int ConsecutiveFailures { get; set; }

        public DateTime? LastBilledAt { get; set; }

        [StringLength(200)]
        public string? LastResult { get; set; }

        // An opaque token from the payment gateway. The card number itself is never stored.
        [Required]
        [StringLength(100)]
        public string PaymentToken { get; set; } = string.Empty;

        [StringLength(20)]
        public string? CardBrand { get; set; }

        [StringLength(4)]
        public string? CardLast4 { get; set; }

        public int? CreatedByStaffId { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        // Stops two billing runs from charging the same schedule at once.
        [Timestamp]
        public byte[]? RowVersion { get; set; }

        [NotMapped]
        public bool IsLive => Status is BillingScheduleStatus.Active or BillingScheduleStatus.PastDue;

        public static DateTime AddPeriod(DateTime date, PlanBillingFrequency frequency) => frequency switch
        {
            PlanBillingFrequency.Weekly => date.AddDays(7),
            PlanBillingFrequency.Monthly => date.AddMonths(1),
            PlanBillingFrequency.Quarterly => date.AddMonths(3),
            PlanBillingFrequency.Annually => date.AddYears(1),
            _ => date.AddMonths(1)
        };
    }

    public enum BillingScheduleStatus
    {
        Active,
        // The last attempt failed; it is retried on the next billing run.
        PastDue,
        Paused,
        Cancelled
    }
}
