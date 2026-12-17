using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using System.Security.Claims;
using Wellness_Center_Management_System.Components;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// A factory (not a scoped DbContext) because Blazor Server components live for the whole circuit;
// each operation creates and disposes its own short-lived context.
builder.Services.AddDbContextFactory<WellnessCenterContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// Cookie auth. The claims stored in the cookie are built in AuthHelper.CreatePrincipal.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/access-denied";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddCascadingAuthenticationState();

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

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
