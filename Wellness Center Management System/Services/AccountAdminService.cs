using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public sealed record AccountRow(
        int UserId, string Name, string Email, string Type, string? Role, string Status, string? Phone, string? AccessCard, DateTime CreatedAt);

    // TemporaryPassword is shown once to the administrator and never stored in the clear.
    public sealed record AccountResult(bool Success, string Message, string? TemporaryPassword = null);

    // Everything the system administrator does to other people's accounts. Each method re-checks on the server that the caller is an
    // administrator, refuses changes that would leave the center with no administrator, and writes an audit record with the reason.
    public static class AccountAdminService
    {
        public static readonly IReadOnlyList<string> AccountTypes = new[] { "Member", "Staff", "HouseholdAccount" };

        public static Task<bool> CanManageAsync(WellnessCenterContext db, int userId) =>
            TrainerBookingService.IsAdminAsync(db, userId);

        private static AccountResult Fail(string message) => new(false, message);

        private static async Task<AccountResult?> DenyAsync(WellnessCenterContext db, int actingUserId, string what)
        {
            if (await CanManageAsync(db, actingUserId))
            {
                return null;
            }

            await AuditService.LogAsync(AuditCategory.Security, AuditActions.AccessDenied,
                $"Blocked attempt to {what} (administrator only).", AuditSeverity.Warning, succeeded: false);
            return Fail("Only an administrator can do that.");
        }

        // Phone and access card are partly hidden in lists: an administrator who only needs to tell accounts apart doesn't need them in full.
        public static string Mask(string? value, int keep = 4)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Length <= keep ? new string('•', value.Length) : new string('•', value.Length - keep) + value[^keep..];
        }

        private static string StatusOf(User user) => user switch
        {
            Member m => m.MembershipStatus.ToString(),
            Staff s => s.Status.ToString(),
            HouseholdAccount h => h.AccountStatus.ToString(),
            _ => "Active"
        };

        public static async Task<List<AccountRow>> GetAccountsAsync(WellnessCenterContext db, string? search, string? type)
        {
            var query = db.Users.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(type))
            {
                query = query.Where(u => u.UserType == type);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                query = query.Where(u => u.Name.Contains(term) || u.Email.Contains(term));
            }

            var users = await query.OrderBy(u => u.Name).Take(300).ToListAsync();
            return users.Select(u => new AccountRow(
                u.UserId, u.Name, u.Email, u.UserType ?? "User", (u as Staff)?.Role, StatusOf(u), Mask(u.Phone), Mask(u.AccessCardId), u.CreatedAt)).ToList();
        }

        private static async Task<bool> IsLastActiveAdminAsync(WellnessCenterContext db, int targetId) =>
            !await db.Staff.AnyAsync(s => s.Role == RoleCatalog.Administrator && s.Status == StaffStatus.Active && s.UserId != targetId);

        public static async Task<AccountResult> ChangeRoleAsync(WellnessCenterContext db, int actingUserId, int targetId, string newRole, string reason)
        {
            if (await DenyAsync(db, actingUserId, "change a staff role") is { } denied)
            {
                return denied;
            }

            reason = reason.Trim();
            if (reason.Length < 5)
            {
                return Fail("Give a reason for the change (at least 5 characters).");
            }

            var definition = RoleCatalog.Find(newRole);
            if (definition is null)
            {
                return Fail("Choose one of the listed roles.");
            }

            var target = await db.Staff.FirstOrDefaultAsync(s => s.UserId == targetId);
            if (target is null)
            {
                return Fail("Only staff accounts have roles.");
            }

            var oldRole = target.Role;
            if (oldRole == definition.Name)
            {
                return Fail("They already have that role.");
            }

            if (oldRole == RoleCatalog.Administrator)
            {
                if (targetId == actingUserId)
                {
                    return Fail("You can't remove your own administrator role. Ask another administrator.");
                }

                if (await IsLastActiveAdminAsync(db, targetId))
                {
                    return Fail("This is the only active administrator. Make someone else an administrator first.");
                }
            }

            var before = RoleCatalog.PermissionsFor(oldRole);
            var after = definition.Permissions;
            target.UpdateRole(definition.Name);
            await db.SaveChangesAsync();
            AccountSnapshots.Invalidate(targetId);

            var gained = after.Except(before).ToList();
            var lost = before.Except(after).ToList();
            await AuditService.LogAsync(AuditCategory.Permissions, AuditActions.RoleChanged,
                $"{target.Name}'s role changed from {oldRole} to {definition.Name}.", AuditSeverity.Critical, "Staff", targetId.ToString(),
                $"Reason: {AuditService.Trim(reason, 300)}. Gained: {(gained.Count == 0 ? "none" : string.Join(", ", gained))}. Lost: {(lost.Count == 0 ? "none" : string.Join(", ", lost))}.");
            return new AccountResult(true, $"{target.Name} is now {definition.Name}. It takes effect on their next page load.");
        }

        public static async Task<AccountResult> SetStatusAsync(WellnessCenterContext db, int actingUserId, int targetId, string status, string reason)
        {
            if (await DenyAsync(db, actingUserId, "change an account status") is { } denied)
            {
                return denied;
            }

            reason = reason.Trim();
            if (reason.Length < 5)
            {
                return Fail("Give a reason for the change (at least 5 characters).");
            }

            var target = await db.Users.FirstOrDefaultAsync(u => u.UserId == targetId);
            if (target is null)
            {
                return Fail("That account no longer exists.");
            }

            var old = StatusOf(target);
            var deactivating = status == "Inactive";
            if (deactivating && targetId == actingUserId)
            {
                return Fail("You can't deactivate your own account.");
            }

            switch (target)
            {
                case Staff staff:
                    if (!Enum.TryParse<StaffStatus>(status, out var staffStatus) || !Enum.IsDefined(staffStatus))
                    {
                        return Fail("Unknown status.");
                    }

                    if (staffStatus != StaffStatus.Active && staff.Role == RoleCatalog.Administrator && await IsLastActiveAdminAsync(db, targetId))
                    {
                        return Fail("This is the only active administrator, so the account must stay active.");
                    }

                    if (staffStatus == StaffStatus.Inactive)
                    {
                        staff.DeactivateStaff();
                    }
                    else
                    {
                        staff.Status = staffStatus;
                    }

                    break;
                case Member member:
                    // Holds are made through membership requests, so an administrator only switches an account on or off.
                    if (status is not ("Active" or "Inactive"))
                    {
                        return Fail("Members can be set to Active or Inactive here. Holds go through membership requests.");
                    }

                    if (status == "Inactive")
                    {
                        member.DeactivateAccount();
                    }
                    else
                    {
                        member.MembershipStatus = Enum.Parse<MemberMembershipStatus>(status);
                    }

                    break;
                case HouseholdAccount household:
                    if (!Enum.TryParse<HouseholdAccountStatus>(status, out var householdStatus) || !Enum.IsDefined(householdStatus))
                    {
                        return Fail("Unknown status.");
                    }

                    if (householdStatus == HouseholdAccountStatus.Inactive)
                    {
                        household.DeactivateAccount();
                    }
                    else
                    {
                        household.AccountStatus = householdStatus;
                    }

                    break;
                default:
                    return Fail("That kind of account has no status.");
            }

            if (old == status)
            {
                return Fail($"The account is already {status}.");
            }

            await db.SaveChangesAsync();
            AccountSnapshots.Invalidate(targetId);
            await AuditService.LogAsync(AuditCategory.Account, AuditActions.StatusChanged,
                $"{target.Name}'s account changed from {old} to {status}.", deactivating ? AuditSeverity.Warning : AuditSeverity.Info,
                target.UserType, targetId.ToString(), $"Reason: {AuditService.Trim(reason, 300)}.");
            return new AccountResult(true, $"{target.Name} is now {status}.");
        }

        public static async Task<AccountResult> CreateStaffAsync(
            WellnessCenterContext db, IPasswordHasher<User> hasher, int actingUserId, string name, string email, string role)
        {
            if (await DenyAsync(db, actingUserId, "create a staff account") is { } denied)
            {
                return denied;
            }

            name = name.Trim();
            email = email.Trim();
            if (name.Length < 2 || name.Length > 100)
            {
                return Fail("Enter the person's name.");
            }

            if (!new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email) || email.Length > 254)
            {
                return Fail("Enter a valid email address.");
            }

            var definition = RoleCatalog.Find(role);
            if (definition is null)
            {
                return Fail("Choose one of the listed roles.");
            }

            if (await db.Users.AnyAsync(u => u.Email == email))
            {
                return Fail("An account with that email already exists.");
            }

            var temporary = NewTemporaryPassword();
            var staff = new Staff { Name = name, Email = email, Role = definition.Name, Status = StaffStatus.Active, UserType = "Staff" };
            staff.PasswordHash = hasher.HashPassword(staff, temporary);
            db.Staff.Add(staff);
            await db.SaveChangesAsync();

            await AuditService.LogAsync(AuditCategory.Permissions, AuditActions.AccountCreated,
                $"Staff account created for {name} as {definition.Name}.", AuditSeverity.Warning, "Staff", staff.UserId.ToString(), email);
            return new AccountResult(true, $"Account created for {name}.", temporary);
        }

        public static async Task<AccountResult> ResetPasswordAsync(
            WellnessCenterContext db, IPasswordHasher<User> hasher, int actingUserId, int targetId, string reason)
        {
            if (await DenyAsync(db, actingUserId, "reset a password") is { } denied)
            {
                return denied;
            }

            reason = reason.Trim();
            if (reason.Length < 5)
            {
                return Fail("Give a reason for the reset (at least 5 characters).");
            }

            if (targetId == actingUserId)
            {
                return Fail("Use Change Password to change your own password.");
            }

            var target = await db.Users.FirstOrDefaultAsync(u => u.UserId == targetId);
            if (target is null)
            {
                return Fail("That account no longer exists.");
            }

            var temporary = NewTemporaryPassword();
            target.PasswordHash = hasher.HashPassword(target, temporary);
            await db.SaveChangesAsync();
            await AuditService.LogAsync(AuditCategory.Security, AuditActions.PasswordReset,
                $"Password reset for {target.Name}.", AuditSeverity.Warning, target.UserType, targetId.ToString(), $"Reason: {AuditService.Trim(reason, 300)}.");
            return new AccountResult(true, $"Password reset for {target.Name}.", temporary);
        }

        // Twelve characters from an alphabet without look-alikes (no 0/O or 1/l/I), drawn from the system's secure random source.
        private static string NewTemporaryPassword()
        {
            const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz";
            const string digits = "23456789";
            const string all = letters + digits;
            var chars = new char[12];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
            }

            chars[0] = letters[RandomNumberGenerator.GetInt32(letters.Length)];
            chars[^1] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
            return new string(chars);
        }
    }
}
