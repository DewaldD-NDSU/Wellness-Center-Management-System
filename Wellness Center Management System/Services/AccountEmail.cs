using System.Text;

namespace Wellness_Center_Management_System.Services
{
    // Dependents never sign in, but every account row needs a unique email. This builds a readable placeholder for them
    // and lets the pages show "No email" instead of the made-up address.
    public static class AccountEmail
    {
        public const string DependentDomain = "dependents.wellness.local";
        private const string LegacyDomain = "household.invalid";

        // For example "blake.smith.h4.a1b2c3@dependents.wellness.local": the name and household make it recognisable,
        // the short random suffix keeps it unique even for two dependents with the same name.
        public static string ForDependent(string name, int householdId)
        {
            var slug = new StringBuilder();
            foreach (var ch in name.Trim().ToLowerInvariant())
            {
                if (ch is >= 'a' and <= 'z' or >= '0' and <= '9')
                {
                    slug.Append(ch);
                }
                else if (slug.Length > 0 && slug[^1] != '.')
                {
                    slug.Append('.');
                }
            }

            var local = slug.ToString().Trim('.');
            if (local.Length == 0)
            {
                local = "dependent";
            }

            if (local.Length > 40)
            {
                local = local[..40].TrimEnd('.');
            }

            var suffix = Guid.NewGuid().ToString("N")[..6];
            return $"{local}.h{householdId}.{suffix}@{DependentDomain}";
        }

        public static bool IsPlaceholder(string? email) =>
            email is not null
            && (email.EndsWith("@" + DependentDomain, StringComparison.OrdinalIgnoreCase)
                || email.EndsWith("@" + LegacyDomain, StringComparison.OrdinalIgnoreCase));

        // What to show on screen: the real email, or a plain note for a dependent without one.
        public static string Display(string? email) =>
            IsPlaceholder(email) ? "No email (dependent)" : email ?? string.Empty;
    }
}
