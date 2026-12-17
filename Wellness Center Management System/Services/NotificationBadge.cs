namespace Wellness_Center_Management_System.Services
{
    // Lets the inbox page tell the bell in the page header that the unread count changed (one per signed-in browser tab).
    public sealed class NotificationBadge
    {
        public event Action? Changed;

        public void Notify() => Changed?.Invoke();
    }
}
