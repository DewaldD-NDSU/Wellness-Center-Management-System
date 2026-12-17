using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Models.Interfaces
{
    public interface IBillingRecord
    {
        int TransactionId { get; set; }
        int MemberId { get; set; }
        decimal Amount { get; set; }
        string Currency { get; set; }
        DateTime Timestamp { get; set; }
        string PaymentToken { get; set; }
        BillingPaymentStatus PaymentStatus { get; set; }
        string? ReceiptUrl { get; set; }

        void ApplyAdjustment(decimal amount);
        void RefundTransaction(decimal amount);
        void ProcessPayment(bool success, string? gatewayReference, string? failureReason);
        void GenerateReceipt();
    }
}
