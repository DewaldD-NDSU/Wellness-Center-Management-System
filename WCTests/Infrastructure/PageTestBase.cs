using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Wellness_Center_Management_System.Services.Payments;

namespace WCTests.Infrastructure;

// Base class for Blazor component tests. It is a DbTestBase (real LocalDB, wiped between tests) plus a bUnit context that has the
// services every page injects. Sign a user in with SignIn(user) BEFORE rendering; the claims come from the real AuthHelper.CreatePrincipal,
// so role and permission checks behave exactly as they do in the running site. Call SignOut() to render as an anonymous visitor.
public abstract class PageTestBase : DbTestBase
{
    protected BunitContext Ctx { get; private set; } = null!;

    protected BunitAuthorizationContext Auth { get; private set; } = null!;

    protected SimulatedPaymentGateway Gateway { get; private set; } = null!;

    [TestInitialize]
    public void InitializePageContext()
    {
        Ctx = new BunitContext();
        Ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        Ctx.JSInterop.Setup<int[]>("wcUi.getDismissedBanners").SetResult(Array.Empty<int>());
        Ctx.Services.AddSingleton(Factory);
        Gateway = new SimulatedPaymentGateway();
        Ctx.Services.AddSingleton<IPaymentGateway>(Gateway);
        Ctx.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        Ctx.Services.AddSingleton<NotificationBadge>();
        Ctx.Services.AddQuickGridEntityFrameworkAdapter();
        Auth = Ctx.AddAuthorization();
    }

    [TestCleanup]
    public void DisposePageContext() => Ctx?.Dispose();

    // Statically rendered pages (Edit profile, Login, ...) read the signed-in user from a cascading HttpContext; wrap them with HttpContext.
    protected HttpContext HttpContext { get; private set; } = NewHttpContext(null);

    // Pages that re-issue the login cookie call HttpContext.SignInAsync, which needs an IAuthenticationService behind RequestServices.
    private static HttpContext NewHttpContext(System.Security.Claims.ClaimsPrincipal? principal)
    {
        var services = new ServiceCollection();
        services.AddSingleton<Microsoft.AspNetCore.Authentication.IAuthenticationService, StubAuthenticationService>();
        var context = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        if (principal is not null) context.User = principal;
        return context;
    }

    private sealed class StubAuthenticationService : Microsoft.AspNetCore.Authentication.IAuthenticationService
    {
        public Task<Microsoft.AspNetCore.Authentication.AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(Microsoft.AspNetCore.Authentication.AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties) => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties) => Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, System.Security.Claims.ClaimsPrincipal principal, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties)
        {
            context.Items["signed-in"] = principal;
            return Task.CompletedTask;
        }

        public Task SignOutAsync(HttpContext context, string? scheme, Microsoft.AspNetCore.Authentication.AuthenticationProperties? properties) => Task.CompletedTask;
    }

    protected void SignIn(User user)
    {
        var principal = AuthHelper.CreatePrincipal(user);
        HttpContext = NewHttpContext(principal);
        Auth.SetAuthorized(user.Name);
        Auth.SetClaims(principal.Claims.ToArray());
    }

    protected void SignOut()
    {
        HttpContext = NewHttpContext(null);
        Auth.SetNotAuthorized();
    }
}
