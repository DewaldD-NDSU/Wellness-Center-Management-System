namespace Wellness_Center_Management_System.Components
{
    // One entry on a CalendarView. Color is a Bootstrap-style name: primary, success, warning, danger, secondary or info.
    // Data carries whatever the page needs back when the entry is clicked.
    public sealed record CalendarEvent(
        string Key,
        DateTime Start,
        DateTime End,
        string Title,
        string? Detail = null,
        string Color = "primary",
        bool Muted = false,
        object? Data = null,
        bool Actionable = true);

    public sealed record CalendarLegendItem(string Color, string Label);
}
