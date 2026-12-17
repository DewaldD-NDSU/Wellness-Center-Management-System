using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    // Records every create, change and delete of the record types that matter for money, membership, pricing, policy and settings,
    // no matter which page or service made the change. Only the record types listed in Watched are recorded, so adding a new
    // sensitive table to the audit trail is a one-line change.
    public sealed class AuditSaveInterceptor : SaveChangesInterceptor
    {
        private static readonly Dictionary<Type, AuditCategory> Watched = new()
        {
            [typeof(BillingRecord)] = AuditCategory.Financial,
            [typeof(BillingAdjustment)] = AuditCategory.Financial,
            [typeof(BillingSchedule)] = AuditCategory.Financial,
            [typeof(GuestDayPass)] = AuditCategory.Financial,
            [typeof(MembershipPlan)] = AuditCategory.Membership,
            [typeof(Member)] = AuditCategory.Membership,
            [typeof(MembershipRequest)] = AuditCategory.Membership,
            [typeof(HouseholdAccount)] = AuditCategory.Membership,
            [typeof(ServiceCatalog)] = AuditCategory.Facility,
            [typeof(Announcement)] = AuditCategory.Facility,
            [typeof(PolicyDocument)] = AuditCategory.Policy,
            [typeof(PolicyConsent)] = AuditCategory.Policy,
            // Settings, hours and closures are logged by FacilityService with readable old → new values.
            [typeof(Amenity)] = AuditCategory.Settings,
            [typeof(Equipment)] = AuditCategory.Maintenance,
            [typeof(MaintenanceTicket)] = AuditCategory.Maintenance
        };

        // Bookkeeping that changes on its own and says nothing about what a person did.
        private static readonly HashSet<string> Quiet = new(StringComparer.OrdinalIgnoreCase)
        {
            "UpdatedAt", "LastLogin", "LastLoginAt", "LastModified", "LastAttemptAt"
        };

        private sealed class Draft
        {
            public required EntityEntry Entry { get; init; }
            public required EntityState State { get; init; }
            public required AuditCategory Category { get; init; }
            public required string TypeName { get; init; }
            public string? Key { get; set; }
            public string? Details { get; init; }
        }

        private readonly ConditionalWeakTable<DbContext, List<Draft>> pending = new();

        private static string KeyOf(EntityEntry entry) =>
            string.Join('-', entry.Properties.Where(p => p.Metadata.IsPrimaryKey()).Select(p => p.CurrentValue ?? p.OriginalValue));

        private static string Show(object? value) => value switch
        {
            null => "(none)",
            DateTime d => d.ToString("yyyy-MM-dd HH:mm"),
            _ => AuditService.Trim(value.ToString(), 120)
        };

        private void Collect(DbContext? context)
        {
            if (context is null || AuditStore.Factory is null)
            {
                return;
            }

            var drafts = new List<Draft>();
            foreach (var entry in context.ChangeTracker.Entries())
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)
                    || !Watched.TryGetValue(entry.Entity.GetType(), out var category))
                {
                    continue;
                }

                var details = new StringBuilder();
                foreach (var property in entry.Properties)
                {
                    var name = property.Metadata.Name;
                    if (property.Metadata.IsPrimaryKey() || Quiet.Contains(name))
                    {
                        continue;
                    }

                    var secret = AuditService.IsSecret(name);
                    if (entry.State == EntityState.Modified)
                    {
                        if (!property.IsModified || Equals(property.OriginalValue, property.CurrentValue))
                        {
                            continue;
                        }

                        details.Append(name).Append(": ")
                            .Append(secret ? "changed" : $"{Show(property.OriginalValue)} → {Show(property.CurrentValue)}")
                            .Append("; ");
                    }
                    else
                    {
                        var value = entry.State == EntityState.Deleted ? property.OriginalValue : property.CurrentValue;
                        if (value is null)
                        {
                            continue;
                        }

                        details.Append(name).Append(": ").Append(secret ? "(hidden)" : Show(value)).Append("; ");
                    }
                }

                if (entry.State == EntityState.Modified && details.Length == 0)
                {
                    continue;
                }

                drafts.Add(new Draft
                {
                    Entry = entry,
                    State = entry.State,
                    Category = category,
                    TypeName = entry.Metadata.ClrType.Name,
                    Key = entry.State == EntityState.Added ? null : KeyOf(entry),
                    Details = AuditService.Trim(details.ToString().TrimEnd(' ', ';'), 3500)
                });
            }

            pending.Remove(context);
            if (drafts.Count > 0)
            {
                pending.Add(context, drafts);
            }
        }

        private async Task FlushAsync(DbContext? context)
        {
            if (context is null || !pending.TryGetValue(context, out var drafts))
            {
                return;
            }

            pending.Remove(context);
            foreach (var draft in drafts)
            {
                var key = draft.Key ?? KeyOf(draft.Entry);
                var verb = draft.State switch
                {
                    EntityState.Added => "created",
                    EntityState.Deleted => "deleted",
                    _ => "updated"
                };

                await AuditService.WriteAsync(new AuditEntry(
                    draft.Category,
                    draft.TypeName + draft.State,
                    $"{draft.TypeName} {key} {verb}",
                    draft.State == EntityState.Deleted ? AuditSeverity.Warning : AuditSeverity.Info,
                    TargetType: draft.TypeName,
                    TargetId: key,
                    Details: draft.Details));
            }
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Collect(eventData.Context);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Collect(eventData.Context);
            return result;
        }

        public override async ValueTask<int> SavedChangesAsync(
            SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            await FlushAsync(eventData.Context);
            return result;
        }

        public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        {
            FlushAsync(eventData.Context).GetAwaiter().GetResult();
            return result;
        }

        public override void SaveChangesFailed(DbContextErrorEventData eventData)
        {
            if (eventData.Context is not null)
            {
                pending.Remove(eventData.Context);
            }
        }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            SaveChangesFailed(eventData);
            return Task.CompletedTask;
        }
    }
}
