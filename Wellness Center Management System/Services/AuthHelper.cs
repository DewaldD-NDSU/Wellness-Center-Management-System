using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Wellness_Center_Management_System.Models;

namespace Wellness_Center_Management_System.Services
{
    public static class AuthHelper
    {
        // UserType doubles as the role claim, which is what [Authorize(Roles = ...)] checks.
        // Administrator staff also get an "Admin" role.
        public static ClaimsPrincipal CreatePrincipal(User user)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new(ClaimTypes.Name, user.Name),
                new(ClaimTypes.Email, user.Email),
                new(ClaimTypes.Role, user.UserType ?? "User")
            };

            if (user is Staff { Role: "Administrator" })
            {
                claims.Add(new Claim(ClaimTypes.Role, "Admin"));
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
