using System.Security.Claims;
using Wellness_Center_Management_System.Services;

namespace Wellness_Center_Management_System.Components
{
    // One tab on a hub page. The tab is available when the person holds any of the listed permissions (or none are listed)
    // and is in one of the listed roles (or none are listed).
    public sealed record HubTabItem(string Href, string Label, string[]? AnyPermission = null, string? Roles = null)
    {
        public bool IsAllowed(ClaimsPrincipal user)
        {
            if (user.Identity?.IsAuthenticated != true)
            {
                return false;
            }

            var permissionOk = AnyPermission is null or { Length: 0 }
                || AnyPermission.Any(p => user.HasClaim(Permissions.ClaimType, p));
            var roleOk = string.IsNullOrWhiteSpace(Roles)
                || Roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(user.IsInRole);
            return permissionOk && roleOk;
        }
    }
}
