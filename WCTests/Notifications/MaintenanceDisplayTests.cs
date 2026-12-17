using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Notifications;

[TestClass]
public sealed class MaintenanceDisplayTests
{
    [TestMethod]
    [DataRow(MaintenanceTicketStatus.Open, "bg-primary")]
    [DataRow(MaintenanceTicketStatus.InProgress, "bg-info text-dark")]
    [DataRow(MaintenanceTicketStatus.OutOfOrder, "bg-danger")]
    [DataRow(MaintenanceTicketStatus.PendingApproval, "bg-warning text-dark")]
    [DataRow(MaintenanceTicketStatus.Resolved, "bg-success")]
    [DataRow(MaintenanceTicketStatus.Unrepairable, "bg-dark")]
    public void StatusClass_MapsEachTicketStatus(MaintenanceTicketStatus status, string expected) =>
        Assert.AreEqual(expected, MaintenanceDisplay.StatusClass(status));

    [TestMethod]
    [DataRow(MaintenancePriority.Urgent, "bg-danger")]
    [DataRow(MaintenancePriority.High, "bg-warning text-dark")]
    [DataRow(MaintenancePriority.Normal, "bg-secondary")]
    [DataRow(MaintenancePriority.Low, "bg-light text-dark border")]
    public void PriorityClass_MapsEachPriority(MaintenancePriority priority, string expected) =>
        Assert.AreEqual(expected, MaintenanceDisplay.PriorityClass(priority));

    [TestMethod]
    [DataRow(EquipmentStatus.Available, "bg-success")]
    [DataRow(EquipmentStatus.OutOfOrder, "bg-danger")]
    [DataRow(EquipmentStatus.Retired, "bg-dark")]
    public void EquipmentStatusClass_MapsEachStatus(EquipmentStatus status, string expected) =>
        Assert.AreEqual(expected, MaintenanceDisplay.EquipmentStatusClass(status));

    [TestMethod]
    [DataRow(EquipmentStatus.Available, "Available")]
    [DataRow(EquipmentStatus.OutOfOrder, "Out of order")]
    [DataRow(EquipmentStatus.Retired, "Retired")]
    public void EquipmentStatusName_ReadsNaturally(EquipmentStatus status, string expected) =>
        Assert.AreEqual(expected, MaintenanceDisplay.EquipmentStatusName(status));
}
