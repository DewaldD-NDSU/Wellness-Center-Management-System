using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public enum MaintenanceOutcome
    {
        Success,
        NotFound,
        NotAllowed,
        Invalid,
        InvalidState
    }

    public readonly record struct MaintenanceResult(MaintenanceOutcome Outcome, string Message, int? TicketId = null)
    {
        public bool Succeeded => Outcome == MaintenanceOutcome.Success;
    }

    public enum RepairOutcome
    {
        Repaired,
        Unrepairable
    }

    public sealed record TicketInput(int? EquipmentId, string Location, string Description, MaintenancePriority Priority, bool TakeOutOfService);

    public sealed record TicketRow(MaintenanceTicket Ticket, string? EquipmentName, string ReporterName, string? TechnicianName);

    public sealed record EquipmentRow(Equipment Equipment, int ActiveTickets);

    // Maintenance tickets, their history, and the equipment they take out of service. Static like the other services:
    // each method takes the context and the acting user, and re-checks permissions on the server.
    public static class MaintenanceService
    {
        public const string AdministratorRole = "Administrator";

        public static bool IsActive(MaintenanceTicketStatus status) =>
            status is MaintenanceTicketStatus.Open or MaintenanceTicketStatus.InProgress
                or MaintenanceTicketStatus.OutOfOrder or MaintenanceTicketStatus.PendingApproval;

        // Statuses a technician or manager can still work on (a ticket waiting for approval is the manager's to decide).
        public static bool IsWorkable(MaintenanceTicketStatus status) =>
            status is MaintenanceTicketStatus.Open or MaintenanceTicketStatus.InProgress or MaintenanceTicketStatus.OutOfOrder;

        public static bool CanWorkOn(MaintenanceTicket ticket, int userId, bool isManager) =>
            IsWorkable(ticket.Status) && (isManager || ticket.AssignedTechnicianId == userId);

        private static MaintenanceResult Fail(MaintenanceOutcome outcome, string message) => new(outcome, message);

        private static MaintenanceResult Done(string message, int? ticketId = null) =>
            new(MaintenanceOutcome.Success, message, ticketId);

        private static Task<Staff?> GetStaffAsync(WellnessCenterContext db, int userId) =>
            db.Staff.AsNoTracking().FirstOrDefaultAsync(s => s.UserId == userId);

        private static bool IsMaintenanceRole(Staff staff) =>
            staff.Role.Contains("Maintenance", StringComparison.OrdinalIgnoreCase);

        public static Task<List<Staff>> GetTechniciansAsync(WellnessCenterContext db) =>
            db.Staff.AsNoTracking().Where(s => s.Role.Contains("Maintenance")).OrderBy(s => s.Name).ToListAsync();

        // ---- History -----------------------------------------------------------------------------------------

        private static void AddEvent(
            WellnessCenterContext db, int? ticketId, int? equipmentId, Staff? actor, MaintenanceEventType type, string summary)
        {
            db.MaintenanceEvents.Add(new MaintenanceEvent
            {
                TicketId = ticketId,
                EquipmentId = equipmentId,
                ActorId = actor?.UserId,
                ActorName = actor?.Name ?? "System",
                Type = type,
                Summary = BillingService.Truncate(summary, 600),
                Timestamp = DateTime.UtcNow
            });
        }

        public static Task<List<MaintenanceEvent>> GetTicketHistoryAsync(WellnessCenterContext db, int ticketId) =>
            db.MaintenanceEvents.AsNoTracking()
                .Where(e => e.TicketId == ticketId)
                .OrderBy(e => e.Timestamp).ThenBy(e => e.EventId)
                .ToListAsync();

        public static Task<List<MaintenanceEvent>> GetEquipmentHistoryAsync(WellnessCenterContext db, int equipmentId, int take = 25) =>
            db.MaintenanceEvents.AsNoTracking()
                .Where(e => e.EquipmentId == equipmentId)
                .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.EventId)
                .Take(take)
                .ToListAsync();

        // ---- Notifications -----------------------------------------------------------------------------------

        private static string Label(MaintenanceTicket ticket, Equipment? equipment) =>
            $"Ticket #{ticket.TicketId} ({equipment?.Name ?? ticket.Location})";

        private static async Task NotifyManagersAsync(
            WellnessCenterContext db, int exceptUserId, string subject, string body, int ticketId)
        {
            var managerIds = await db.Staff.AsNoTracking()
                .Where(s => s.Role == AdministratorRole && s.UserId != exceptUserId)
                .Select(s => s.UserId)
                .ToListAsync();

            foreach (var managerId in managerIds)
            {
                await NotificationService.QueueAsync(db, managerId, NotificationCategory.Maintenance, subject, body, $"/maintenance/{ticketId}");
            }

            await NotificationService.SaveQuietlyAsync(db);
        }

        private static async Task NotifyPeopleAsync(
            WellnessCenterContext db, IEnumerable<int?> userIds, int exceptUserId, string subject, string body, int ticketId)
        {
            foreach (var userId in userIds.Where(id => id.HasValue && id.Value != exceptUserId).Select(id => id!.Value).Distinct())
            {
                await NotificationService.QueueAsync(db, userId, NotificationCategory.Maintenance, subject, body, $"/maintenance/{ticketId}");
            }

            await NotificationService.SaveQuietlyAsync(db);
        }

        // ---- Equipment availability --------------------------------------------------------------------------

        private static void TakeOutOfService(WellnessCenterContext db, Equipment equipment, MaintenanceTicket ticket, Staff actor)
        {
            ticket.TakenOutOfService = true;
            if (equipment.Status != EquipmentStatus.Available)
            {
                return;
            }

            equipment.Status = EquipmentStatus.OutOfOrder;
            equipment.StatusChangedAt = DateTime.UtcNow;
            var closes = equipment.ClosesLocationWhenUnavailable ? $" Sessions in {equipment.Location} can't be reserved until it is back." : string.Empty;
            AddEvent(db, ticket.TicketId, equipment.EquipmentId, actor, MaintenanceEventType.EquipmentOutOfService,
                $"{equipment.Name} was taken out of service.{closes}");
        }

        // Equipment comes back only when no other ticket is still holding it out of service.
        private static async Task<bool> TryReturnToServiceAsync(WellnessCenterContext db, Equipment equipment, MaintenanceTicket closing, Staff actor)
        {
            closing.TakenOutOfService = false;
            if (equipment.Status != EquipmentStatus.OutOfOrder)
            {
                return false;
            }

            var stillHeld = await db.MaintenanceTickets.AnyAsync(t =>
                t.EquipmentId == equipment.EquipmentId && t.TicketId != closing.TicketId && t.TakenOutOfService);
            if (stillHeld)
            {
                return false;
            }

            equipment.Status = EquipmentStatus.Available;
            equipment.StatusChangedAt = DateTime.UtcNow;
            AddEvent(db, closing.TicketId, equipment.EquipmentId, actor, MaintenanceEventType.EquipmentReturned,
                $"{equipment.Name} is back in service.");
            return true;
        }

        // Rooms that can't host sessions right now because equipment they depend on is out of order.
        public static async Task<HashSet<string>> GetClosedLocationsAsync(WellnessCenterContext db)
        {
            var locations = await db.EquipmentItems.AsNoTracking()
                .Where(e => e.Status == EquipmentStatus.OutOfOrder && e.ClosesLocationWhenUnavailable)
                .Select(e => e.Location)
                .Distinct()
                .ToListAsync();
            return new HashSet<string>(locations, StringComparer.OrdinalIgnoreCase);
        }

        public static async Task<bool> IsLocationClosedAsync(WellnessCenterContext db, string location)
        {
            var closed = await GetClosedLocationsAsync(db);
            return closed.Contains(location);
        }

        // ---- 13.1 Submit -------------------------------------------------------------------------------------

        public static async Task<MaintenanceResult> SubmitAsync(WellnessCenterContext db, int actingUserId, TicketInput input)
        {
            var actor = await GetStaffAsync(db, actingUserId);
            if (actor is null)
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only employees can submit maintenance tickets.");
            }

            var description = (input.Description ?? string.Empty).Trim();
            if (description.Length < 5 || description.Length > 1000)
            {
                return Fail(MaintenanceOutcome.Invalid, "Describe the problem in 5 to 1000 characters.");
            }

            if (!Enum.IsDefined(input.Priority))
            {
                return Fail(MaintenanceOutcome.Invalid, "Choose a priority.");
            }

            Equipment? equipment = null;
            if (input.EquipmentId is int equipmentId)
            {
                equipment = await db.EquipmentItems.FirstOrDefaultAsync(e => e.EquipmentId == equipmentId);
                if (equipment is null)
                {
                    return Fail(MaintenanceOutcome.NotFound, "That equipment could not be found.");
                }

                if (equipment.Status == EquipmentStatus.Retired)
                {
                    return Fail(MaintenanceOutcome.Invalid, "That equipment has been retired.");
                }
            }

            var location = (input.Location ?? string.Empty).Trim();
            if (location.Length == 0 && equipment is not null)
            {
                location = equipment.Location;
            }

            if (location.Length < 2 || location.Length > 100)
            {
                return Fail(MaintenanceOutcome.Invalid, "Choose the equipment, or enter where the problem is.");
            }

            if (input.TakeOutOfService && equipment is null)
            {
                return Fail(MaintenanceOutcome.Invalid, "Choose the equipment you want taken out of service.");
            }

            await using var transaction = await db.Database.BeginTransactionAsync();

            var ticket = new MaintenanceTicket
            {
                EquipmentId = equipment?.EquipmentId,
                ReportedByStaffId = actor.UserId,
                Location = location,
                IssueDescription = description,
                Priority = input.Priority,
                Status = MaintenanceTicketStatus.Open,
                DateReported = DateTime.UtcNow
            };
            db.MaintenanceTickets.Add(ticket);
            await db.SaveChangesAsync();

            AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.Submitted,
                $"{actor.Name} reported: {BillingService.Truncate(description, 300)}");

            if (input.TakeOutOfService && equipment is not null)
            {
                TakeOutOfService(db, equipment, ticket, actor);
                ticket.Status = MaintenanceTicketStatus.OutOfOrder;
                AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.StatusChanged,
                    "Status set to Out of order because the equipment is unsafe or unusable.");
            }

            await db.SaveChangesAsync();
            await transaction.CommitAsync();

            var outOfService = ticket.TakenOutOfService ? " The equipment was taken out of service." : string.Empty;
            await NotifyManagersAsync(db, actor.UserId,
                $"New {ticket.Priority} maintenance ticket: {equipment?.Name ?? location}",
                $"{actor.Name} reported a problem at {location}: {BillingService.Truncate(description, 200)}{outOfService}",
                ticket.TicketId);

            return Done($"Ticket #{ticket.TicketId} was submitted and added to the maintenance queue.", ticket.TicketId);
        }

        // ---- 13.2 Assign and update --------------------------------------------------------------------------

        public static async Task<MaintenanceResult> AssignAsync(WellnessCenterContext db, int actingUserId, int ticketId, int technicianId)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only managers can assign maintenance tickets.");
            }

            var actor = await GetStaffAsync(db, actingUserId);
            var ticket = await db.MaintenanceTickets.FirstOrDefaultAsync(t => t.TicketId == ticketId);
            if (ticket is null)
            {
                return Fail(MaintenanceOutcome.NotFound, "That ticket could not be found.");
            }

            if (!IsActive(ticket.Status))
            {
                return Fail(MaintenanceOutcome.InvalidState, "Closed tickets can't be reassigned.");
            }

            var technician = await GetStaffAsync(db, technicianId);
            if (technician is null || !IsMaintenanceRole(technician))
            {
                return Fail(MaintenanceOutcome.Invalid, "Choose a maintenance employee.");
            }

            if (ticket.AssignedTechnicianId == technicianId)
            {
                return Fail(MaintenanceOutcome.InvalidState, $"The ticket is already assigned to {technician.Name}.");
            }

            var equipment = await LoadEquipmentAsync(db, ticket);
            var previous = ticket.AssignedTechnicianId is int previousId
                ? await db.Users.AsNoTracking().Where(u => u.UserId == previousId).Select(u => u.Name).FirstOrDefaultAsync()
                : null;

            ticket.AssignedTechnicianId = technicianId;
            AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.Assigned,
                previous is null ? $"Assigned to {technician.Name}." : $"Reassigned from {previous} to {technician.Name}.");
            await db.SaveChangesAsync();

            await NotifyPeopleAsync(db, new int?[] { technicianId }, actingUserId,
                $"Maintenance ticket assigned to you: {equipment?.Name ?? ticket.Location}",
                $"{Label(ticket, equipment)} ({ticket.Priority} priority): {BillingService.Truncate(ticket.IssueDescription, 200)}",
                ticket.TicketId);

            return Done($"Ticket #{ticket.TicketId} was assigned to {technician.Name}.", ticket.TicketId);
        }

        public static async Task<MaintenanceResult> UpdateStatusAsync(
            WellnessCenterContext db, int actingUserId, int ticketId, MaintenanceTicketStatus newStatus, string? note)
        {
            if (newStatus is not (MaintenanceTicketStatus.Open or MaintenanceTicketStatus.InProgress or MaintenanceTicketStatus.OutOfOrder))
            {
                return Fail(MaintenanceOutcome.Invalid, "Use Mark repaired or Mark unrepairable to close a ticket.");
            }

            var actor = await GetStaffAsync(db, actingUserId);
            var ticket = await db.MaintenanceTickets.FirstOrDefaultAsync(t => t.TicketId == ticketId);
            if (actor is null || ticket is null)
            {
                return Fail(MaintenanceOutcome.NotFound, "That ticket could not be found.");
            }

            var isManager = await BillingAccess.IsManagerAsync(db, actingUserId);
            if (!isManager && ticket.AssignedTechnicianId != actingUserId)
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only the assigned employee or a manager can update this ticket.");
            }

            if (!IsWorkable(ticket.Status))
            {
                return Fail(MaintenanceOutcome.InvalidState, ticket.Status == MaintenanceTicketStatus.PendingApproval
                    ? "The repair is waiting for a manager's approval."
                    : "This ticket is closed.");
            }

            if (ticket.Status == newStatus)
            {
                return Fail(MaintenanceOutcome.InvalidState, $"The ticket is already {StatusName(newStatus)}.");
            }

            var equipment = await LoadEquipmentAsync(db, ticket);
            if (newStatus == MaintenanceTicketStatus.OutOfOrder)
            {
                if (equipment is null || equipment.Status == EquipmentStatus.Retired)
                {
                    return Fail(MaintenanceOutcome.Invalid, "Only tickets for equipment can be set to Out of order.");
                }

                TakeOutOfService(db, equipment, ticket, actor);
            }

            var previous = ticket.Status;
            ticket.Status = newStatus;
            var trimmedNote = (note ?? string.Empty).Trim();
            AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.StatusChanged,
                $"Status changed from {StatusName(previous)} to {StatusName(newStatus)}." + (trimmedNote.Length > 0 ? $" {trimmedNote}" : string.Empty));
            await db.SaveChangesAsync();

            return Done($"Ticket #{ticket.TicketId} is now {StatusName(newStatus)}.", ticket.TicketId);
        }

        // ---- 13.3 Resolve ------------------------------------------------------------------------------------

        public static async Task<MaintenanceResult> CompleteAsync(
            WellnessCenterContext db, int actingUserId, int ticketId, RepairOutcome outcome, string notes)
        {
            var actor = await GetStaffAsync(db, actingUserId);
            var ticket = await db.MaintenanceTickets.FirstOrDefaultAsync(t => t.TicketId == ticketId);
            if (actor is null || ticket is null)
            {
                return Fail(MaintenanceOutcome.NotFound, "That ticket could not be found.");
            }

            var isManager = await BillingAccess.IsManagerAsync(db, actingUserId);
            if (!isManager && ticket.AssignedTechnicianId != actingUserId)
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only the assigned employee or a manager can update this ticket.");
            }

            if (!IsWorkable(ticket.Status))
            {
                return Fail(MaintenanceOutcome.InvalidState, ticket.Status == MaintenanceTicketStatus.PendingApproval
                    ? "The repair is already waiting for a manager's approval."
                    : "This ticket is already closed.");
            }

            var trimmed = (notes ?? string.Empty).Trim();
            if (trimmed.Length < 5 || trimmed.Length > 1000)
            {
                return Fail(MaintenanceOutcome.Invalid, "Describe the work that was done in 5 to 1000 characters.");
            }

            var equipment = await LoadEquipmentAsync(db, ticket);
            ticket.ResolutionNotes = trimmed;

            if (outcome == RepairOutcome.Unrepairable)
            {
                ticket.Status = MaintenanceTicketStatus.Unrepairable;
                ticket.DateResolved = DateTime.UtcNow;
                if (equipment is not null && equipment.Status != EquipmentStatus.Retired)
                {
                    TakeOutOfService(db, equipment, ticket, actor);
                }

                AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.MarkedUnrepairable,
                    $"Marked unrepairable: {trimmed}" + (equipment is null ? string.Empty : " The equipment stays out of service until a manager retires or replaces it."));
                await db.SaveChangesAsync();

                await NotifyManagersAsync(db, actingUserId,
                    $"Unrepairable: {equipment?.Name ?? ticket.Location}",
                    $"{Label(ticket, equipment)} can't be repaired. {trimmed} Decide whether to retire the equipment.",
                    ticket.TicketId);

                return Done($"Ticket #{ticket.TicketId} was closed as unrepairable. The equipment stays out of service.", ticket.TicketId);
            }

            if (isManager)
            {
                // A manager completing the work is also the approver.
                AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.RepairCompleted, $"Repair completed: {trimmed}");
                var returned = await ApproveCoreAsync(db, ticket, equipment, actor);
                await db.SaveChangesAsync();
                await NotifyAfterApprovalAsync(db, ticket, equipment, actingUserId);
                return Done(ApprovalMessage(ticket, equipment, returned), ticket.TicketId);
            }

            ticket.Status = MaintenanceTicketStatus.PendingApproval;
            AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.RepairCompleted,
                $"Repair completed: {trimmed} Waiting for manager approval.");
            await db.SaveChangesAsync();

            await NotifyManagersAsync(db, actingUserId,
                $"Repair ready for approval: {equipment?.Name ?? ticket.Location}",
                $"{actor.Name} finished work on {Label(ticket, equipment)}: {BillingService.Truncate(trimmed, 200)}",
                ticket.TicketId);

            return Done($"The repair on ticket #{ticket.TicketId} was recorded and sent to a manager for approval.", ticket.TicketId);
        }

        public static async Task<MaintenanceResult> ApproveRepairAsync(WellnessCenterContext db, int actingUserId, int ticketId)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only managers can approve repairs.");
            }

            var actor = await GetStaffAsync(db, actingUserId);
            var ticket = await db.MaintenanceTickets.FirstOrDefaultAsync(t => t.TicketId == ticketId);
            if (ticket is null)
            {
                return Fail(MaintenanceOutcome.NotFound, "That ticket could not be found.");
            }

            if (ticket.Status != MaintenanceTicketStatus.PendingApproval)
            {
                return Fail(MaintenanceOutcome.InvalidState, "This ticket isn't waiting for approval.");
            }

            var equipment = await LoadEquipmentAsync(db, ticket);
            var returned = await ApproveCoreAsync(db, ticket, equipment, actor);
            await db.SaveChangesAsync();
            await NotifyAfterApprovalAsync(db, ticket, equipment, actingUserId);

            return Done(ApprovalMessage(ticket, equipment, returned), ticket.TicketId);
        }

        public static async Task<MaintenanceResult> RejectRepairAsync(WellnessCenterContext db, int actingUserId, int ticketId, string reason)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only managers can reject repairs.");
            }

            var trimmed = (reason ?? string.Empty).Trim();
            if (trimmed.Length < 5 || trimmed.Length > 500)
            {
                return Fail(MaintenanceOutcome.Invalid, "Explain what still needs work (5 to 500 characters).");
            }

            var actor = await GetStaffAsync(db, actingUserId);
            var ticket = await db.MaintenanceTickets.FirstOrDefaultAsync(t => t.TicketId == ticketId);
            if (ticket is null)
            {
                return Fail(MaintenanceOutcome.NotFound, "That ticket could not be found.");
            }

            if (ticket.Status != MaintenanceTicketStatus.PendingApproval)
            {
                return Fail(MaintenanceOutcome.InvalidState, "This ticket isn't waiting for approval.");
            }

            var equipment = await LoadEquipmentAsync(db, ticket);
            ticket.Status = MaintenanceTicketStatus.InProgress;
            AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.RepairRejected,
                $"Repair not approved, sent back for more work: {trimmed}");
            await db.SaveChangesAsync();

            await NotifyPeopleAsync(db, new[] { ticket.AssignedTechnicianId }, actingUserId,
                $"Repair sent back: {equipment?.Name ?? ticket.Location}",
                $"{Label(ticket, equipment)} needs more work: {trimmed}",
                ticket.TicketId);

            return Done($"Ticket #{ticket.TicketId} was sent back to the technician.", ticket.TicketId);
        }

        private static async Task<bool> ApproveCoreAsync(WellnessCenterContext db, MaintenanceTicket ticket, Equipment? equipment, Staff? actor)
        {
            ticket.Status = MaintenanceTicketStatus.Resolved;
            ticket.DateResolved = DateTime.UtcNow;
            AddEvent(db, ticket.TicketId, ticket.EquipmentId, actor, MaintenanceEventType.RepairApproved, "Repair approved and the ticket closed.");

            if (equipment is null || equipment.Status == EquipmentStatus.Retired)
            {
                ticket.TakenOutOfService = false;
                return false;
            }

            return await TryReturnToServiceAsync(db, equipment, ticket, actor!);
        }

        private static string ApprovalMessage(MaintenanceTicket ticket, Equipment? equipment, bool returned)
        {
            if (returned)
            {
                return $"Ticket #{ticket.TicketId} is resolved and {equipment!.Name} is back in service.";
            }

            return equipment is { Status: EquipmentStatus.OutOfOrder }
                ? $"Ticket #{ticket.TicketId} is resolved, but {equipment.Name} stays out of service because another open ticket is holding it."
                : $"Ticket #{ticket.TicketId} is resolved.";
        }

        private static Task NotifyAfterApprovalAsync(WellnessCenterContext db, MaintenanceTicket ticket, Equipment? equipment, int actingUserId) =>
            NotifyPeopleAsync(db, new int?[] { ticket.AssignedTechnicianId, ticket.ReportedByStaffId }, actingUserId,
                $"Repair approved: {equipment?.Name ?? ticket.Location}",
                $"{Label(ticket, equipment)} was resolved.", ticket.TicketId);

        private static Task<Equipment?> LoadEquipmentAsync(WellnessCenterContext db, MaintenanceTicket ticket) =>
            ticket.EquipmentId is int id
                ? db.EquipmentItems.FirstOrDefaultAsync(e => e.EquipmentId == id)
                : Task.FromResult<Equipment?>(null);

        // ---- Equipment management ----------------------------------------------------------------------------

        public static async Task<MaintenanceResult> AddEquipmentAsync(
            WellnessCenterContext db, int actingUserId, string name, string location, string? category, bool closesLocation)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only managers can add equipment.");
            }

            name = (name ?? string.Empty).Trim();
            location = (location ?? string.Empty).Trim();
            category = (category ?? string.Empty).Trim();
            if (name.Length < 2 || name.Length > 100 || location.Length < 2 || location.Length > 100 || category.Length > 50)
            {
                return Fail(MaintenanceOutcome.Invalid, "Enter a name and a location (2 to 100 characters each).");
            }

            if (await db.EquipmentItems.AnyAsync(e => e.Name == name && e.Location == location && e.Status != EquipmentStatus.Retired))
            {
                return Fail(MaintenanceOutcome.Invalid, "That equipment is already listed for that location.");
            }

            var actor = await GetStaffAsync(db, actingUserId);
            var equipment = new Equipment { Name = name, Location = location, Category = category, ClosesLocationWhenUnavailable = closesLocation };
            db.EquipmentItems.Add(equipment);
            await db.SaveChangesAsync();

            AddEvent(db, null, equipment.EquipmentId, actor, MaintenanceEventType.EquipmentAdded, $"{name} was added in {location}.");
            await db.SaveChangesAsync();
            return Done($"{name} was added.");
        }

        public static async Task<MaintenanceResult> SetClosesLocationAsync(WellnessCenterContext db, int actingUserId, int equipmentId, bool closesLocation)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only managers can change equipment settings.");
            }

            var equipment = await db.EquipmentItems.FirstOrDefaultAsync(e => e.EquipmentId == equipmentId);
            if (equipment is null)
            {
                return Fail(MaintenanceOutcome.NotFound, "That equipment could not be found.");
            }

            if (equipment.ClosesLocationWhenUnavailable == closesLocation)
            {
                return Done("No change was needed.");
            }

            var actor = await GetStaffAsync(db, actingUserId);
            equipment.ClosesLocationWhenUnavailable = closesLocation;
            AddEvent(db, null, equipment.EquipmentId, actor, MaintenanceEventType.EquipmentUpdated,
                closesLocation
                    ? $"Sessions in {equipment.Location} are now blocked while {equipment.Name} is out of order."
                    : $"Sessions in {equipment.Location} are no longer blocked when {equipment.Name} is out of order.");
            await db.SaveChangesAsync();
            return Done("The setting was saved.");
        }

        public static async Task<MaintenanceResult> RetireEquipmentAsync(WellnessCenterContext db, int actingUserId, int equipmentId, string reason)
        {
            if (!await BillingAccess.IsManagerAsync(db, actingUserId))
            {
                return Fail(MaintenanceOutcome.NotAllowed, "Only managers can retire equipment.");
            }

            var trimmed = (reason ?? string.Empty).Trim();
            if (trimmed.Length < 5 || trimmed.Length > 400)
            {
                return Fail(MaintenanceOutcome.Invalid, "Give a reason for retiring the equipment (5 to 400 characters).");
            }

            var equipment = await db.EquipmentItems.FirstOrDefaultAsync(e => e.EquipmentId == equipmentId);
            if (equipment is null)
            {
                return Fail(MaintenanceOutcome.NotFound, "That equipment could not be found.");
            }

            if (equipment.Status == EquipmentStatus.Retired)
            {
                return Fail(MaintenanceOutcome.InvalidState, "That equipment is already retired.");
            }

            var actor = await GetStaffAsync(db, actingUserId);
            equipment.Status = EquipmentStatus.Retired;
            equipment.StatusChangedAt = DateTime.UtcNow;
            AddEvent(db, null, equipment.EquipmentId, actor, MaintenanceEventType.EquipmentRetired, $"{equipment.Name} was retired: {trimmed}");

            // Nothing is left to repair, so any open tickets for it are closed.
            var open = await db.MaintenanceTickets
                .Where(t => t.EquipmentId == equipmentId && (t.Status == MaintenanceTicketStatus.Open
                    || t.Status == MaintenanceTicketStatus.InProgress
                    || t.Status == MaintenanceTicketStatus.OutOfOrder
                    || t.Status == MaintenanceTicketStatus.PendingApproval))
                .ToListAsync();
            foreach (var ticket in open)
            {
                ticket.Status = MaintenanceTicketStatus.Unrepairable;
                ticket.DateResolved = DateTime.UtcNow;
                ticket.ResolutionNotes ??= "Closed because the equipment was retired.";
                AddEvent(db, ticket.TicketId, equipmentId, actor, MaintenanceEventType.MarkedUnrepairable,
                    "Closed because the equipment was retired.");
            }

            await db.SaveChangesAsync();
            return Done($"{equipment.Name} was retired" + (open.Count > 0 ? $" and {open.Count} open ticket(s) were closed." : "."));
        }

        // ---- Queries -----------------------------------------------------------------------------------------

        public static async Task<List<TicketRow>> GetTicketsAsync(WellnessCenterContext db, bool activeOnly, int? involvingUserId = null)
        {
            var query = db.MaintenanceTickets.AsNoTracking().AsQueryable();
            query = activeOnly
                ? query.Where(t => t.Status == MaintenanceTicketStatus.Open || t.Status == MaintenanceTicketStatus.InProgress
                    || t.Status == MaintenanceTicketStatus.OutOfOrder || t.Status == MaintenanceTicketStatus.PendingApproval)
                : query.Where(t => t.Status == MaintenanceTicketStatus.Resolved || t.Status == MaintenanceTicketStatus.Unrepairable);

            if (involvingUserId is int userId)
            {
                query = query.Where(t => t.AssignedTechnicianId == userId || t.ReportedByStaffId == userId);
            }

            var rows = await LoadRowsAsync(db, query);
            return activeOnly
                ? rows.OrderByDescending(r => r.Ticket.Priority).ThenBy(r => r.Ticket.DateReported).ToList()
                : rows.OrderByDescending(r => r.Ticket.DateResolved ?? r.Ticket.DateReported).ToList();
        }

        public static async Task<TicketRow?> GetTicketAsync(WellnessCenterContext db, int ticketId) =>
            (await LoadRowsAsync(db, db.MaintenanceTickets.AsNoTracking().Where(t => t.TicketId == ticketId))).FirstOrDefault();

        private static async Task<List<TicketRow>> LoadRowsAsync(WellnessCenterContext db, IQueryable<MaintenanceTicket> tickets)
        {
            var rows = await (
                from t in tickets
                join e in db.EquipmentItems on t.EquipmentId equals (int?)e.EquipmentId into equipmentGroup
                from e in equipmentGroup.DefaultIfEmpty()
                join r in db.Users on t.ReportedByStaffId equals r.UserId into reporterGroup
                from r in reporterGroup.DefaultIfEmpty()
                join a in db.Users on t.AssignedTechnicianId equals (int?)a.UserId into technicianGroup
                from a in technicianGroup.DefaultIfEmpty()
                select new { Ticket = t, EquipmentName = e.Name, Reporter = r.Name, Technician = a.Name }
            ).ToListAsync();

            return rows.Select(r => new TicketRow(r.Ticket, r.EquipmentName, r.Reporter ?? "Unknown", r.Technician)).ToList();
        }

        public static async Task<List<EquipmentRow>> GetEquipmentAsync(WellnessCenterContext db, bool includeRetired)
        {
            var query = db.EquipmentItems.AsNoTracking().AsQueryable();
            if (!includeRetired)
            {
                query = query.Where(e => e.Status != EquipmentStatus.Retired);
            }

            var items = await query.OrderBy(e => e.Location).ThenBy(e => e.Name).ToListAsync();
            var counts = await db.MaintenanceTickets.AsNoTracking()
                .Where(t => t.EquipmentId != null
                    && (t.Status == MaintenanceTicketStatus.Open || t.Status == MaintenanceTicketStatus.InProgress
                        || t.Status == MaintenanceTicketStatus.OutOfOrder || t.Status == MaintenanceTicketStatus.PendingApproval))
                .GroupBy(t => t.EquipmentId!.Value)
                .Select(g => new { Id = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.Id, g => g.Count);

            return items.Select(e => new EquipmentRow(e, counts.GetValueOrDefault(e.EquipmentId))).ToList();
        }

        public static string StatusName(MaintenanceTicketStatus status) => status switch
        {
            MaintenanceTicketStatus.InProgress => "In progress",
            MaintenanceTicketStatus.OutOfOrder => "Out of order",
            MaintenanceTicketStatus.PendingApproval => "Awaiting approval",
            _ => status.ToString()
        };
    }
}
