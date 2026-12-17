using Wellness_Center_Management_System.Services.Payments;

namespace Wellness_Center_Management_System.Components.Pages
{
    // Holds card fields only while a form is open. Clear() wipes them as soon as the gateway has been called.
    public sealed class CardEntry
    {
        public string Holder { get; set; } = string.Empty;
        public string Number { get; set; } = string.Empty;
        public int Month { get; set; } = 12;
        public int Year { get; set; } = DateTime.Today.Year + 2;
        public string Cvc { get; set; } = string.Empty;

        public CardDetails ToDetails() => new(Number, Holder, Month, Year, Cvc);

        public void Fill(string number)
        {
            Number = number;
            Month = 12;
            Year = DateTime.Today.Year + 2;
            Cvc = "123";
        }

        public void Reset(string? holder = null)
        {
            Clear();
            Holder = holder ?? string.Empty;
        }

        public void Clear()
        {
            Number = string.Empty;
            Cvc = string.Empty;
        }
    }
}
