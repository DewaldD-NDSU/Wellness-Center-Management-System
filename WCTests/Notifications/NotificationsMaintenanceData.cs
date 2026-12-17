using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Billing;

namespace WCTests.Notifications;

// A manager, a maintenance technician, a front desk reporter and one treadmill in the gym.
internal sealed record NotificationsMaintenanceScene(Staff Manager, Staff Technician, Staff Reporter, Equipment Treadmill);

internal static class NotificationsMaintenanceData
{
    public static async Task<NotificationsMaintenanceScene> SeedAsync(WellnessCenterContext db, bool closesLocation = false)
    {
        var manager = await BillingTestData.AddManagerAsync(db, "Mia Manager");
        var technician = await NotificationsTestData.AddTechnicianAsync(db, "Tom Technician");
        var reporter = await BillingTestData.AddFrontDeskAsync(db, "Rita Reporter");
        var treadmill = await NotificationsTestData.AddEquipmentAsync(db, "Treadmill 1", "Gym", closesLocation: closesLocation);
        return new NotificationsMaintenanceScene(manager, technician, reporter, treadmill);
    }

    public static Task<MaintenanceTicket> TicketAsync(WellnessCenterContext db, int ticketId) =>
        db.MaintenanceTickets.AsNoTracking().SingleAsync(t => t.TicketId == ticketId);

    public static Task<Equipment> EquipmentAsync(WellnessCenterContext db, int equipmentId) =>
        db.EquipmentItems.AsNoTracking().SingleAsync(e => e.EquipmentId == equipmentId);

    public static Task<List<MaintenanceEvent>> EventsAsync(WellnessCenterContext db, int? ticketId = null) =>
        db.MaintenanceEvents.AsNoTracking().Where(e => ticketId == null || e.TicketId == ticketId).OrderBy(e => e.EventId).ToListAsync();

    public static Task<List<Notification>> MaintenanceNotesAsync(WellnessCenterContext db, int userId) =>
        db.Notifications.AsNoTracking()
            .Where(n => n.UserId == userId && n.Category == NotificationCategory.Maintenance)
            .OrderBy(n => n.NotificationId)
            .ToListAsync();
}
