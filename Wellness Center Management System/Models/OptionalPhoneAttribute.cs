using System.ComponentModel.DataAnnotations;

namespace Wellness_Center_Management_System.Models
{
    // [Phone] treats an empty text box ("") as an invalid number, so a box labelled "optional" still blocked the form.
    // This checks the number only when something was typed; a blank box is simply left out.
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
    public sealed class OptionalPhoneAttribute : ValidationAttribute
    {
        private static readonly PhoneAttribute PhoneCheck = new();

        public OptionalPhoneAttribute() : base("The {0} field is not a valid phone number.")
        {
        }

        public override bool IsValid(object? value) =>
            value is null || (value is string text && (string.IsNullOrWhiteSpace(text) || PhoneCheck.IsValid(text.Trim())));
    }
}
