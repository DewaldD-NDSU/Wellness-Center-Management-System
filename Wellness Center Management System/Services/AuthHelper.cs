using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public static class AuthHelper
    {
        public const string StaffRoleClaim = "StaffRole";

        // A deactivated account can't sign in, and an open session stops working the next time it is checked.
        public static bool IsActive(User user) => user switch
        {
            Member m => m.MembershipStatus != MemberMembershipStatus.Inactive,
            HouseholdAccount h => h.AccountStatus != HouseholdAccountStatus.Inactive,
            Staff s => s.Status != StaffStatus.Inactive,
            _ => true
        };

        // The part of a sign-in that can change while someone is signed in: their identity, role and permissions.
        public static string Fingerprint(ClaimsPrincipal principal) =>
            string.Join('|', principal.Claims
                .Where(c => c.Type == ClaimTypes.NameIdentifier || c.Type == ClaimTypes.Role
                    || c.Type == Permissions.ClaimType || c.Type == StaffRoleClaim)
                .Select(c => c.Type + "=" + c.Value)
                .Order(StringComparer.Ordinal));

        // UserType doubles as the role claim, which is what [Authorize(Roles = ...)] checks.
        // Managers also get a "Manager" role, and administrators get "Manager" and "Admin".
        public static ClaimsPrincipal CreatePrincipal(User user)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new(ClaimTypes.Name, user.Name),
                new(ClaimTypes.Email, user.Email),
                new(ClaimTypes.Role, user.UserType ?? "User")
            };

            if (user is Staff staff)
            {
                claims.Add(new Claim(StaffRoleClaim, staff.Role));
                if (RoleCatalog.IsManagerLevel(staff.Role))
                {
                    claims.Add(new Claim(ClaimTypes.Role, "Manager"));
                }

                if (staff.Role == RoleCatalog.Administrator)
                {
                    claims.Add(new Claim(ClaimTypes.Role, "Admin"));
                }

                foreach (var permission in RoleCatalog.PermissionsFor(staff.Role))
                {
                    claims.Add(new Claim(Permissions.ClaimType, permission));
                }
            }

            return new ClaimsPrincipal(
                new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        }

        // Only allow redirects back into this site. Rejects "//host" and "/\host", which browsers treat as external.
        public static bool IsLocalUrl(string? url) =>
            !string.IsNullOrEmpty(url)
            && url[0] == '/'
            && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
    }
}
