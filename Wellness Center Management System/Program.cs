using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
using Wellness_Center_Management_System.Components;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// A factory (not a scoped DbContext) because Blazor Server components live for the whole circuit;
// each operation creates and disposes its own short-lived context. The interceptor adds financial, membership, pricing and
// policy changes to the audit trail wherever they are saved from.
builder.Services.AddDbContextFactory<WellnessCenterContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"))
        .AddInterceptors(new AuditSaveInterceptor()));

// Cookie auth. The claims stored in the cookie are built in AuthHelper.CreatePrincipal.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/access-denied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;

        // The cookie is never readable from script and is only sent from this site.
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;

        // Checked on every page request: a deactivated account is signed out, and a changed role takes effect immediately.
        options.Events.OnValidatePrincipal = async context =>
        {
            var path = context.Request.Path.Value ?? string.Empty;
            if (Path.HasExtension(path) || path.StartsWith("/_framework", StringComparison.Ordinal))
            {
                return;
            }

            var factory = context.HttpContext.RequestServices.GetRequiredService<IDbContextFactory<WellnessCenterContext>>();
            var actor = AuditActor.From(context.HttpContext);
            AccountSnapshot? snapshot = null;
            if (int.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            {
                snapshot = await AccountSnapshots.GetAsync(factory, userId);
            }

            if (snapshot is null || !snapshot.Active)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                await AuditService.WriteAsync(new AuditEntry(AuditCategory.Security, AuditActions.SessionEnded,
                    $"{actor.Name}'s session was ended because the account is deactivated or removed.", AuditSeverity.Warning,
                    TargetType: "User", TargetId: actor.Id?.ToString(), Actor: actor));
                return;
            }

            if (snapshot.Fingerprint != AuthHelper.Fingerprint(context.Principal!))
            {
                context.ReplacePrincipal(snapshot.Fresh);
                context.ShouldRenew = true;
            }
        };
    });

// Every permission is a policy of the same name: [Authorize(Policy = Permissions.ManageUsers)].
builder.Services.AddAuthorization(options =>
{
    foreach (var (key, _) in Permissions.All)
    {
        options.AddPolicy(key, policy => policy.RequireClaim(Permissions.ClaimType, key));
    }
});
builder.Services.AddCascadingAuthenticationState();

// Keeps live Blazor circuits in step with the database and attributes each action to the signed-in person.
builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingAuthStateProvider>();
builder.Services.AddScoped<CircuitHandler, AuditCircuitHandler>();
builder.Services.AddHostedService<FacilityRulesRefresher>();

builder.Services.AddQuickGridEntityFrameworkAdapter();

builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();

// Marks registrations as Expired once their session has ended.
builder.Services.AddHostedService<Wellness_Center_Management_System.Services.ReservationExpiryService>();

// Starts approved holds, cancellations and plan changes on their effective date, and ends holds when they run out.
builder.Services.AddHostedService<Wellness_Center_Management_System.Services.MembershipChangeWorker>();

// Reminders, renewal notices and the send/retry queue for email, SMS and push. The channels are simulated (they only write to the
// log); a real provider only needs to implement INotificationChannel.
builder.Services.AddSingleton<Wellness_Center_Management_System.Services.Notifications.INotificationChannel,
    Wellness_Center_Management_System.Services.Notifications.SimulatedEmailChannel>();
builder.Services.AddSingleton<Wellness_Center_Management_System.Services.Notifications.INotificationChannel,
    Wellness_Center_Management_System.Services.Notifications.SimulatedSmsChannel>();
builder.Services.AddSingleton<Wellness_Center_Management_System.Services.Notifications.INotificationChannel,
    Wellness_Center_Management_System.Services.Notifications.SimulatedPushChannel>();
builder.Services.AddScoped<Wellness_Center_Management_System.Services.NotificationBadge>();
builder.Services.AddHostedService<Wellness_Center_Management_System.Services.NotificationWorker>();

// The external payment processor. Simulated in development; a real processor only needs to implement IPaymentGateway.
builder.Services.AddSingleton<Wellness_Center_Management_System.Services.Payments.IPaymentGateway,
    Wellness_Center_Management_System.Services.Payments.SimulatedPaymentGateway>();

builder.Services.AddDatabaseDeveloperPageExceptionFilter();

var app = builder.Build();


using (var scope = app.Services.CreateScope())
{
    // Apply pending migrations first so the schema matches the model before seeding or serving requests.
    // Seeding only runs against an empty database (see SeedData.Initialize).
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<WellnessCenterContext>>();
    using var db = factory.CreateDbContext();
    db.Database.Migrate();
    SeedData.Initialize(scope.ServiceProvider);

    // Switched on only after seeding, so loading the sample data doesn't fill the audit trail with thousands of rows.
    FacilityRules.ReloadAsync(db).GetAwaiter().GetResult();
    AuditStore.Factory = factory;
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.UseAuthentication();

// Browser protections, and no caching of signed-in pages so private records don't linger in a shared computer's cache.
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "same-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        if (context.User.Identity?.IsAuthenticated == true && !Path.HasExtension(context.Request.Path.Value))
        {
            headers["Cache-Control"] = "no-store";
        }

        return Task.CompletedTask;
    });

    // The audit trail names whoever made this request; Blazor events inside a circuit are attributed by AuditCircuitHandler.
    AuditActor.Set(AuditActor.From(context));
    await next();
});

app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();

// Sign-out and deactivation are plain HTTP endpoints because the auth cookie can only be cleared on an
// HTTP response, which an interactive Blazor circuit can't produce. Antiforgery is validated by hand.
app.MapPost("/logout", async (HttpContext httpContext, IAntiforgery antiforgery) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(httpContext);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest();
    }

    if (httpContext.User.Identity?.IsAuthenticated == true)
    {
        await AuditService.LogAsync(AuditCategory.Security, AuditActions.LoggedOut, $"{AuditActor.Current.Name} signed out.");
    }

    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/");
});

app.MapPost("/deactivate-account", async (HttpContext httpContext, IAntiforgery antiforgery,
    IDbContextFactory<WellnessCenterContext> dbFactory) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(httpContext);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest();
    }

    if (!int.TryParse(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
    {
        return Results.Unauthorized();
    }

    // Deactivation is a soft delete: the row and its history stay, and Login.razor refuses inactive accounts.
    // The user is always taken from the cookie, never from the request, so nobody can deactivate someone else.
    await using var db = await dbFactory.CreateDbContextAsync();
    var account = await db.Users.FirstOrDefaultAsync(u => u.UserId == userId);
    switch (account)
    {
        case Member member:
            member.MembershipStatus = MemberMembershipStatus.Inactive;
            break;
        case HouseholdAccount household:
            household.DeactivateHousehold();
            break;
        default:
            // Staff and plain users are deactivated by an administrator instead.
            return Results.Forbid();
    }
    await db.SaveChangesAsync();

    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/");
}).RequireAuthorization();

Wellness_Center_Management_System.Services.ReportEndpoints.MapReportEndpoints(app);
app.MapAuditEndpoints();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
