using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;

namespace Wellness_Center_Management_System.Services
{
    public sealed record AccountSnapshot(bool Active, string Fingerprint, ClaimsPrincipal Fresh, DateTime LoadedAt);

    // The sign-in cookie holds the role and permissions as they were at sign-in. This re-reads the account so that a role change or
    // a deactivation takes effect within seconds instead of when the cookie expires. Results are kept for a few seconds so a page
    // full of requests doesn't mean a page full of queries; an administrator's change clears the entry at once.
    public static class AccountSnapshots
    {
        private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(10);
        private static readonly ConcurrentDictionary<int, AccountSnapshot> Cache = new();

        public static void Invalidate(int userId) => Cache.TryRemove(userId, out _);

        public static async Task<AccountSnapshot?> GetAsync(IDbContextFactory<WellnessCenterContext> factory, int userId)
        {
            if (Cache.TryGetValue(userId, out var cached) && DateTime.UtcNow - cached.LoadedAt < Lifetime)
            {
                return cached;
            }

            await using var db = await factory.CreateDbContextAsync();
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == userId);
            if (user is null)
            {
                Cache.TryRemove(userId, out _);
                return null;
            }

            var fresh = AuthHelper.CreatePrincipal(user);
            var snapshot = new AccountSnapshot(AuthHelper.IsActive(user), AuthHelper.Fingerprint(fresh), fresh, DateTime.UtcNow);
            Cache[userId] = snapshot;
            return snapshot;
        }
    }

    // Checks a live Blazor circuit against the database every half minute; a circuit whose account was deactivated or whose role
    // changed is signed out instead of carrying on with old permissions.
    public sealed class RevalidatingAuthStateProvider : RevalidatingServerAuthenticationStateProvider
    {
        private readonly IDbContextFactory<WellnessCenterContext> factory;

        public RevalidatingAuthStateProvider(ILoggerFactory loggerFactory, IDbContextFactory<WellnessCenterContext> factory)
            : base(loggerFactory)
        {
            this.factory = factory;
        }

        protected override TimeSpan RevalidationInterval => TimeSpan.FromSeconds(30);

        protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
        {
            var user = authenticationState.User;
            if (user.Identity?.IsAuthenticated != true)
            {
                return true;
            }

            if (!int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                return false;
            }

            var snapshot = await AccountSnapshots.GetAsync(factory, userId);
            return snapshot is { Active: true } && snapshot.Fingerprint == AuthHelper.Fingerprint(user);
        }
    }

    // Tells the audit trail who is acting while a Blazor event runs, so every change made from a page is attributed to the signed-in person.
    public sealed class AuditCircuitHandler : CircuitHandler
    {
        private readonly AuthenticationStateProvider authState;

        public AuditCircuitHandler(AuthenticationStateProvider authState)
        {
            this.authState = authState;
        }

        public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next) =>
            async context =>
            {
                var state = await authState.GetAuthenticationStateAsync();
                AuditActor.Set(AuditActor.From(state.User));
                await next(context);
            };
    }

    // Reloads the facility rules on a timer, so a change saved on another server instance is picked up too.
    public sealed class FacilityRulesRefresher : BackgroundService
    {
        private readonly IDbContextFactory<WellnessCenterContext> factory;
        private readonly ILogger<FacilityRulesRefresher> logger;

        public FacilityRulesRefresher(IDbContextFactory<WellnessCenterContext> factory, ILogger<FacilityRulesRefresher> logger)
        {
            this.factory = factory;
            this.logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
            do
            {
                try
                {
                    await using var db = await factory.CreateDbContextAsync(stoppingToken);
                    await FacilityRules.ReloadAsync(db);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not reload the facility rules.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
    }
}
