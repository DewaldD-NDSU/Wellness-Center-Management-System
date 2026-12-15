using System.Net;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Core_API;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;

var builder = WebApplication.CreateBuilder(args);

// This prototype has no authentication and must not run as a production service.
if (!builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("This API is a local development prototype and cannot run outside Development.");
}

// Allow the local port to be configured, defaulting to 5175.
var port = builder.Configuration.GetValue("LocalApi:Port", 5175);
if (port is < 1 or > 65535)
{
    throw new InvalidOperationException("LocalApi:Port must be between 1 and 65535.");
}

builder.WebHost.ConfigureKestrel(options => options.ListenLocalhost(port));

// Connect the existing EF Core context to the configured SQL Server database.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' is not configured.");

builder.Services.AddDbContext<WellnessCenterContext>(options =>
    options.UseSqlServer(connectionString));
builder.Services.AddOpenApi();

var app = builder.Build();

// Reject requests unless both the client address and requested host are local.
// This is an additional development safeguard, not authentication.
app.Use(async (context, next) =>
{
    var remoteAddress = context.Connection.RemoteIpAddress;
    var host = context.Request.Host.Host;
    var localHost = string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var hostAddress) && IPAddress.IsLoopback(hostAddress));

    if (remoteAddress is null || !IPAddress.IsLoopback(remoteAddress) || !localHost)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    await next();
});

// Publish the generated API description at /openapi/v1.json.
app.MapOpenApi();

// Each group provides list, get-by-ID, create, update, and delete endpoints.
// User routes are separated by their EF Core inheritance discriminator;
// /users contains base User records, not members, staff, or household accounts.
app.MapEntityEndpoints<User>("/users", "User");
app.MapEntityEndpoints<Member>("/members", "Member");
app.MapEntityEndpoints<Staff>("/staff", "Staff");
app.MapEntityEndpoints<HouseholdAccount>("/household-accounts", "HouseholdAccount");

// These routes manage database records; they do not implement business workflows
// such as checking reservation capacity or processing payments.
app.MapEntityEndpoints<Household>("/households");
app.MapEntityEndpoints<StaffSchedule>("/staff-schedules");
app.MapEntityEndpoints<Reservation>("/reservations");
app.MapEntityEndpoints<BillingRecord>("/billing-records");
app.MapEntityEndpoints<AttendanceLog>("/attendance-logs");
app.MapEntityEndpoints<MaintenanceTicket>("/maintenance-tickets");
app.MapEntityEndpoints<PolicyConsent>("/policy-consents");

app.Run();
