using System.Diagnostics.CodeAnalysis;

// EF Core generates the migrations and the model snapshot; they hold no hand-written logic, so they are left out of code coverage.
// A new migration made with "dotnet ef migrations add" needs a line added here to be excluded as well.
namespace Wellness_Center_Management_System.Migrations
{
    [ExcludeFromCodeCoverage] partial class InitialCreate;
    [ExcludeFromCodeCoverage] partial class AddMemberDateOfBirth;
    [ExcludeFromCodeCoverage] partial class AddServiceProviderQualifications;
    [ExcludeFromCodeCoverage] partial class AddGuestDayPass;
    [ExcludeFromCodeCoverage] partial class AddTrainerBooking;
    [ExcludeFromCodeCoverage] partial class AddAttendanceTracking;
    [ExcludeFromCodeCoverage] partial class AddPayments;
    [ExcludeFromCodeCoverage] partial class AddMembershipRequests;
    [ExcludeFromCodeCoverage] partial class AddNotifications;
    [ExcludeFromCodeCoverage] partial class AddMaintenance;
    [ExcludeFromCodeCoverage] partial class AddPolicies;
    [ExcludeFromCodeCoverage] partial class AddSecurityAndSettings;
    [ExcludeFromCodeCoverage] partial class AddFacilityCheckIn;
    [ExcludeFromCodeCoverage] partial class AddScheduling;
    [ExcludeFromCodeCoverage] partial class FixNotificationPreferenceKey;
    [ExcludeFromCodeCoverage] partial class WellnessCenterContextModelSnapshot;
}
