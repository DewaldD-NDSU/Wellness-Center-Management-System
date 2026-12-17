using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Policies;

[TestClass]
public sealed class FacilityHoursTests : DbTestBase
{
    private static readonly TimeSpan Nine = TimeSpan.FromHours(9);
    private static readonly TimeSpan Five = TimeSpan.FromHours(17);

    private static List<HoursInput> FullWeek(TimeSpan opens, TimeSpan closes, bool closed = false) =>
        Enum.GetValues<DayOfWeek>().Select(d => new HoursInput(d, closed, opens, closes)).ToList();

    private static DateTime Monday => PoliciesTestData.NextWeekday(DayOfWeek.Monday);

    // ---- FormatTime / GetWeek ------------------------------------------------------------------------------

    [TestMethod]
    public void FormatTime_ShowsHoursAndMinutes()
    {
        StringAssert.Contains(FacilityService.FormatTime(new TimeSpan(9, 30, 0)), "9:30");
        StringAssert.Contains(FacilityService.FormatTime(new TimeSpan(17, 5, 0)), "5:05");
    }

    [TestMethod]
    public void DefaultHours_AreSixToTen()
    {
        Assert.AreEqual(TimeSpan.FromHours(6), FacilityService.DefaultOpens);
        Assert.AreEqual(TimeSpan.FromHours(22), FacilityService.DefaultCloses);
    }

    [TestMethod]
    public async Task GetWeek_WithNoRowsReturnsSevenDefaultDaysStartingMonday()
    {
        await using var db = NewContext();

        var week = await FacilityService.GetWeekAsync(db, null);

        Assert.AreEqual(7, week.Count);
        Assert.AreEqual(DayOfWeek.Monday, week[0].Day);
        Assert.AreEqual(DayOfWeek.Saturday, week[5].Day);
        Assert.AreEqual(DayOfWeek.Sunday, week[6].Day);
        Assert.IsTrue(week.All(h => h.OpensAt == FacilityService.DefaultOpens && h.ClosesAt == FacilityService.DefaultCloses && !h.IsClosed));
        Assert.IsTrue(week.All(h => h.AmenityId is null));
    }

    [TestMethod]
    public async Task GetWeek_UsesSavedRowsAndOnlyThoseForTheRequestedOwner()
    {
        await using var db = NewContext();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, usesFacilityHours: false);
        await PoliciesTestData.AddHoursAsync(db, null, DayOfWeek.Tuesday, 8, 12);
        await PoliciesTestData.AddHoursAsync(db, amenity.AmenityId, DayOfWeek.Tuesday, 10, 14);
        await PoliciesTestData.AddHoursAsync(db, null, DayOfWeek.Sunday, closed: true);

        var facility = await FacilityService.GetWeekAsync(db, null);
        var own = await FacilityService.GetWeekAsync(db, amenity.AmenityId);

        var tuesday = facility.Single(h => h.Day == DayOfWeek.Tuesday);
        Assert.AreEqual(TimeSpan.FromHours(8), tuesday.OpensAt);
        Assert.AreEqual(TimeSpan.FromHours(12), tuesday.ClosesAt);
        Assert.IsTrue(facility.Single(h => h.Day == DayOfWeek.Sunday).IsClosed);
        Assert.AreEqual(TimeSpan.FromHours(10), own.Single(h => h.Day == DayOfWeek.Tuesday).OpensAt);
        Assert.AreEqual(amenity.AmenityId, own[0].AmenityId);
        Assert.IsFalse(own.Single(h => h.Day == DayOfWeek.Sunday).IsClosed);
    }

    // ---- CheckOpen -----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CheckOpen_WithNoHoursSavedIsOpen()
    {
        await using var db = NewContext();
        var start = Monday.AddHours(3);

        var result = await FacilityService.CheckOpenAsync(db, null, start, start.AddHours(1));

        Assert.IsTrue(result.Open);
        Assert.IsNull(result.Reason);
        Assert.AreSame(OpenCheck.Yes, result);
    }

    [TestMethod]
    public async Task CheckOpen_InsideHoursIncludingBothEdgesIsOpen()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddWeekAsync(db, null);
        var monday = Monday;

        Assert.IsTrue((await FacilityService.CheckOpenAsync(db, null, monday.AddHours(10), monday.AddHours(11))).Open);
        Assert.IsTrue((await FacilityService.CheckOpenAsync(db, null, monday.AddHours(9), monday.AddHours(17))).Open);
    }

    [TestMethod]
    public async Task CheckOpen_BeforeOpeningExplainsTheHours()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddWeekAsync(db, null);
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, null, monday.AddHours(8), monday.AddHours(9));

        Assert.IsFalse(result.Open);
        StringAssert.Contains(result.Reason, "9:00");
        StringAssert.Contains(result.Reason, "5:00");
        StringAssert.Contains(result.Reason, "Mondays");
    }

    [TestMethod]
    public async Task CheckOpen_RunningPastClosingIsRejected()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddWeekAsync(db, null);
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, null, monday.AddHours(16), monday.AddHours(17).AddMinutes(1));

        Assert.IsFalse(result.Open);
        StringAssert.StartsWith(result.Reason, "Open ");
    }

    [TestMethod]
    public async Task CheckOpen_SpanningMidnightIsRejected()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddWeekAsync(db, null, 0, 23);
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, null, monday.AddHours(22), monday.AddDays(1).AddHours(1));

        Assert.IsFalse(result.Open);
    }

    [TestMethod]
    public async Task CheckOpen_ClosedDayIsRejected()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddHoursAsync(db, null, DayOfWeek.Monday, closed: true);
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, null, monday.AddHours(10), monday.AddHours(11));

        Assert.IsFalse(result.Open);
        Assert.AreEqual("Closed on Mondays.", result.Reason);
    }

    [TestMethod]
    public async Task CheckOpen_DayWithNoRowWhileOthersExistIsClosed()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddHoursAsync(db, null, DayOfWeek.Tuesday);
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, null, monday.AddHours(10), monday.AddHours(11));

        Assert.IsFalse(result.Open);
        Assert.AreEqual("Closed on Mondays.", result.Reason);
    }

    [TestMethod]
    public async Task CheckOpen_FacilityClosureBlocksTheFacilityAndEveryAmenity()
    {
        await using var db = NewContext();
        var amenity = await PoliciesTestData.AddAmenityAsync(db);
        var monday = Monday;
        await PoliciesTestData.AddClosureAsync(db, monday, null, "Deep clean");

        var facility = await FacilityService.CheckOpenAsync(db, null, monday.AddHours(10), monday.AddHours(11));
        var room = await FacilityService.CheckOpenAsync(db, amenity.AmenityId, monday.AddHours(10), monday.AddHours(11));
        var otherDay = await FacilityService.CheckOpenAsync(db, null, monday.AddDays(1).AddHours(10), monday.AddDays(1).AddHours(11));

        Assert.IsFalse(facility.Open);
        StringAssert.Contains(facility.Reason, "Deep clean");
        Assert.IsFalse(room.Open);
        StringAssert.Contains(room.Reason, "Deep clean");
        Assert.IsTrue(otherDay.Open);
    }

    [TestMethod]
    public async Task CheckOpen_AmenityClosureOnlyBlocksThatAmenity()
    {
        await using var db = NewContext();
        var pool = await PoliciesTestData.AddAmenityAsync(db, "Pool");
        var gym = await PoliciesTestData.AddAmenityAsync(db, "Gym");
        var monday = Monday;
        await PoliciesTestData.AddClosureAsync(db, monday, pool.AmenityId, "Repairs");

        Assert.IsFalse((await FacilityService.CheckOpenAsync(db, pool.AmenityId, monday.AddHours(10), monday.AddHours(11))).Open);
        Assert.IsTrue((await FacilityService.CheckOpenAsync(db, gym.AmenityId, monday.AddHours(10), monday.AddHours(11))).Open);
        Assert.IsTrue((await FacilityService.CheckOpenAsync(db, null, monday.AddHours(10), monday.AddHours(11))).Open);
    }

    [TestMethod]
    public async Task CheckOpen_UnknownAmenityIsNotInService()
    {
        await using var db = NewContext();
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, 987654, monday.AddHours(10), monday.AddHours(11));

        Assert.IsFalse(result.Open);
        Assert.AreEqual("This area is not in service.", result.Reason);
    }

    [TestMethod]
    public async Task CheckOpen_InactiveAmenityNamesItself()
    {
        await using var db = NewContext();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, "Sauna", active: false);
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, amenity.AmenityId, monday.AddHours(10), monday.AddHours(11));

        Assert.IsFalse(result.Open);
        Assert.AreEqual("Sauna is not in service.", result.Reason);
    }

    [TestMethod]
    public async Task CheckOpen_AmenityWithItsOwnScheduleIgnoresFacilityHours()
    {
        await using var db = NewContext();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, usesFacilityHours: false);
        await PoliciesTestData.AddWeekAsync(db, null, 9, 17);
        await PoliciesTestData.AddWeekAsync(db, amenity.AmenityId, 18, 20);
        var monday = Monday;

        var own = await FacilityService.CheckOpenAsync(db, amenity.AmenityId, monday.AddHours(18), monday.AddHours(19));
        var facilityHoursOnly = await FacilityService.CheckOpenAsync(db, amenity.AmenityId, monday.AddHours(10), monday.AddHours(11));

        Assert.IsTrue(own.Open);
        Assert.IsFalse(facilityHoursOnly.Open);
    }

    [TestMethod]
    public async Task CheckOpen_AmenityFollowingFacilityHoursIgnoresItsOwnRows()
    {
        await using var db = NewContext();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, usesFacilityHours: true);
        await PoliciesTestData.AddWeekAsync(db, null, 9, 17);
        await PoliciesTestData.AddWeekAsync(db, amenity.AmenityId, 18, 20);
        var monday = Monday;

        Assert.IsTrue((await FacilityService.CheckOpenAsync(db, amenity.AmenityId, monday.AddHours(10), monday.AddHours(11))).Open);
        Assert.IsFalse((await FacilityService.CheckOpenAsync(db, amenity.AmenityId, monday.AddHours(18), monday.AddHours(19))).Open);
    }

    [TestMethod]
    public async Task CheckOpen_AmenityWithOwnScheduleButNoRowsIsOpen()
    {
        await using var db = NewContext();
        var amenity = await PoliciesTestData.AddAmenityAsync(db, usesFacilityHours: false);
        await PoliciesTestData.AddWeekAsync(db, null, 9, 17);
        var monday = Monday;

        var result = await FacilityService.CheckOpenAsync(db, amenity.AmenityId, monday.AddHours(3), monday.AddHours(4));

        Assert.IsTrue(result.Open);
    }

    // ---- Booking wrappers ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task CheckFacilityOpenForBooking_AppliesTheEnforceRule()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddWeekAsync(db, null, 9, 17);
        var monday = Monday;

        var enforced = await FacilityService.CheckFacilityOpenForBookingAsync(db, monday.AddHours(3), monday.AddHours(4));
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.EnforceHours, "false"));
        var relaxed = await FacilityService.CheckFacilityOpenForBookingAsync(db, monday.AddHours(3), monday.AddHours(4));

        Assert.IsFalse(enforced.Open);
        Assert.IsTrue(relaxed.Open);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("  ")]
    [DataRow("Po")]
    [DataRow(" Po ")]
    public async Task FindAmenityForRoom_NullForBlankOrTooShortNames(string? room)
    {
        await using var db = NewContext();
        await PoliciesTestData.AddAmenityAsync(db, "Pool");

        Assert.IsNull(await FacilityService.FindAmenityForRoomAsync(db, room));
    }

    [TestMethod]
    public async Task FindAmenityForRoom_PrefersExactThenPartialMatches()
    {
        await using var db = NewContext();
        var swimming = await PoliciesTestData.AddAmenityAsync(db, "Swimming Pool");
        var exact = await PoliciesTestData.AddAmenityAsync(db, "Pool");

        Assert.AreEqual(exact.AmenityId, await FacilityService.FindAmenityForRoomAsync(db, "pool"));
        Assert.AreEqual(swimming.AmenityId, await FacilityService.FindAmenityForRoomAsync(db, "swimming"));
        Assert.IsNull(await FacilityService.FindAmenityForRoomAsync(db, "Squash Court"));
    }

    [TestMethod]
    public async Task CheckRoomOpenForBooking_IgnoresEverythingWhenNotEnforced()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddAmenityAsync(db, "Pool", active: false);
        await PoliciesTestData.SetRulesAsync(db, (SettingCatalog.EnforceHours, "false"));
        var monday = Monday;

        var result = await FacilityService.CheckRoomOpenForBookingAsync(db, "Pool", monday.AddHours(3), monday.AddHours(4));

        Assert.AreSame(OpenCheck.Yes, result);
    }

    [TestMethod]
    public async Task CheckRoomOpenForBooking_ClosedFacilityShortCircuits()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddWeekAsync(db, null, 9, 17);
        var monday = Monday;

        var result = await FacilityService.CheckRoomOpenForBookingAsync(db, "Nothing Like This", monday.AddHours(3), monday.AddHours(4));

        Assert.IsFalse(result.Open);
    }

    [TestMethod]
    public async Task CheckRoomOpenForBooking_RoomWithNoAmenityFollowsTheFacility()
    {
        await using var db = NewContext();
        await PoliciesTestData.AddWeekAsync(db, null, 9, 17);
        var monday = Monday;

        var result = await FacilityService.CheckRoomOpenForBookingAsync(db, "Studio B", monday.AddHours(10), monday.AddHours(11));
        var noRoom = await FacilityService.CheckRoomOpenForBookingAsync(db, null, monday.AddHours(10), monday.AddHours(11));

        Assert.IsTrue(result.Open);
        Assert.IsTrue(noRoom.Open);
    }

    [TestMethod]
    public async Task CheckRoomOpenForBooking_AmenityScheduleAndServiceStatusApply()
    {
        await using var db = NewContext();
        var pool = await PoliciesTestData.AddAmenityAsync(db, "Pool", usesFacilityHours: false);
        await PoliciesTestData.AddWeekAsync(db, null, 6, 22);
        await PoliciesTestData.AddWeekAsync(db, pool.AmenityId, 12, 14);
        var monday = Monday;

        var inside = await FacilityService.CheckRoomOpenForBookingAsync(db, "Pool", monday.AddHours(12), monday.AddHours(13));
        var outside = await FacilityService.CheckRoomOpenForBookingAsync(db, "Pool", monday.AddHours(8), monday.AddHours(9));

        Assert.IsTrue(inside.Open);
        Assert.IsFalse(outside.Open);

        pool.IsActive = false;
        await db.SaveChangesAsync();
        var inactive = await FacilityService.CheckRoomOpenForBookingAsync(db, "Pool", monday.AddHours(12), monday.AddHours(13));
        Assert.AreEqual("Pool is not in service.", inactive.Reason);
    }

    // ---- SaveHours -----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveHours_NonAdminIsDenied()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await FacilityService.SaveHoursAsync(db, manager.UserId, null, FullWeek(Nine, Five));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Only an administrator can change facility settings.", result.Message);
        Assert.AreEqual(0, await NewContext().OperatingHours.CountAsync());
        Assert.AreEqual(1, await NewContext().AuditLogs.CountAsync(a => a.Action == AuditActions.AccessDenied));
    }

    [TestMethod]
    public async Task SaveHours_ClosingBeforeOrAtOpeningIsRejected()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var week = FullWeek(Nine, Five);
        week[2] = new HoursInput(DayOfWeek.Tuesday, false, Nine, Nine);

        var result = await FacilityService.SaveHoursAsync(db, admin.UserId, null, week);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Tuesday: closing time must be after opening time.", result.Message);
        Assert.AreEqual(0, await NewContext().OperatingHours.CountAsync());
    }

    [TestMethod]
    public async Task SaveHours_ClosedDayMayHaveAnyTimes()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var week = new List<HoursInput> { new(DayOfWeek.Sunday, true, Five, Nine) };

        var result = await FacilityService.SaveHoursAsync(db, admin.UserId, null, week);

        Assert.IsTrue(result.Success, result.Message);
        var row = await NewContext().OperatingHours.SingleAsync();
        Assert.IsTrue(row.IsClosed);
        Assert.AreEqual(TimeSpan.Zero, row.OpensAt);
        Assert.AreEqual(TimeSpan.Zero, row.ClosesAt);
    }

    [TestMethod]
    public async Task SaveHours_InsertsRowsForTheFacilityAndAudits()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.SaveHoursAsync(db, admin.UserId, null, FullWeek(Nine, Five));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Hours saved.", result.Message);
        var rows = await NewContext().OperatingHours.ToListAsync();
        Assert.AreEqual(7, rows.Count);
        Assert.IsTrue(rows.All(r => r.AmenityId is null && r.OpensAt == Nine && r.ClosesAt == Five && !r.IsClosed));

        var audit = await NewContext().AuditLogs.SingleAsync(a => a.Action == AuditActions.SettingChanged);
        Assert.AreEqual("OperatingHours", audit.TargetType);
        Assert.AreEqual("facility", audit.TargetId);
        Assert.AreEqual(AuditCategory.Settings, audit.Category);
    }

    [TestMethod]
    public async Task SaveHours_ForAnAmenityUsesItsIdAsTheAuditTarget()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var amenity = await PoliciesTestData.AddAmenityAsync(db, usesFacilityHours: false);

        var result = await FacilityService.SaveHoursAsync(db, admin.UserId, amenity.AmenityId, FullWeek(Nine, Five));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(7, await NewContext().OperatingHours.CountAsync(h => h.AmenityId == amenity.AmenityId));
        var audit = await NewContext().AuditLogs.SingleAsync(a => a.Action == AuditActions.SettingChanged);
        Assert.AreEqual(amenity.AmenityId.ToString(), audit.TargetId);
    }

    [TestMethod]
    public async Task SaveHours_UpdatesOnlyTheDaysThatChanged()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        await FacilityService.SaveHoursAsync(db, admin.UserId, null, FullWeek(Nine, Five));
        var week = FullWeek(Nine, Five);
        week[0] = new HoursInput(DayOfWeek.Sunday, false, Nine, TimeSpan.FromHours(18));
        week[3] = new HoursInput(DayOfWeek.Wednesday, true, Nine, Five);

        var result = await FacilityService.SaveHoursAsync(db, admin.UserId, null, week);

        Assert.AreEqual("Hours saved.", result.Message);
        var rows = await NewContext().OperatingHours.ToListAsync();
        Assert.AreEqual(7, rows.Count);
        Assert.AreEqual(TimeSpan.FromHours(18), rows.Single(r => r.Day == DayOfWeek.Sunday).ClosesAt);
        Assert.IsTrue(rows.Single(r => r.Day == DayOfWeek.Wednesday).IsClosed);
        Assert.AreEqual(Five, rows.Single(r => r.Day == DayOfWeek.Monday).ClosesAt);

        var audits = await NewContext().AuditLogs.Where(a => a.Action == AuditActions.SettingChanged).OrderBy(a => a.AuditId).ToListAsync();
        Assert.AreEqual(2, audits.Count);
        StringAssert.Contains(audits[1].Summary, "Sunday");
        StringAssert.Contains(audits[1].Summary, "Wednesday");
        Assert.IsFalse(audits[1].Summary.Contains("Monday"));
    }

    [TestMethod]
    public async Task SaveHours_IdenticalWeekChangesNothing()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        await FacilityService.SaveHoursAsync(db, admin.UserId, null, FullWeek(Nine, Five));
        await FacilityService.SaveHoursAsync(db, admin.UserId, null, FullWeek(Nine, Five, closed: true));

        var again = await FacilityService.SaveHoursAsync(db, admin.UserId, null, FullWeek(TimeSpan.FromHours(1), TimeSpan.FromHours(2), closed: true));

        Assert.IsTrue(again.Success);
        Assert.AreEqual("Nothing changed.", again.Message);
        Assert.AreEqual(2, await NewContext().AuditLogs.CountAsync(a => a.Action == AuditActions.SettingChanged));
    }

    [TestMethod]
    public async Task SaveHours_FacilityAndAmenityRowsStayIndependent()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var amenity = await PoliciesTestData.AddAmenityAsync(db, usesFacilityHours: false);
        await FacilityService.SaveHoursAsync(db, admin.UserId, null, FullWeek(Nine, Five));

        var result = await FacilityService.SaveHoursAsync(db, admin.UserId, amenity.AmenityId, FullWeek(TimeSpan.FromHours(7), TimeSpan.FromHours(8)));

        Assert.AreEqual("Hours saved.", result.Message);
        Assert.AreEqual(14, await NewContext().OperatingHours.CountAsync());
        Assert.IsTrue(await NewContext().OperatingHours.Where(h => h.AmenityId == null).AllAsync(h => h.OpensAt == Nine));
    }

    // ---- Closures ------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task AddClosure_NonAdminIsDenied()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);

        var result = await FacilityService.AddClosureAsync(db, manager.UserId, DateTime.Today.AddDays(3), "Holiday", null);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Only an administrator can change facility settings.", result.Message);
        Assert.AreEqual(0, await NewContext().FacilityClosures.CountAsync());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("  ")]
    [DataRow(" ab ")]
    public async Task AddClosure_ShortReasonIsRejected(string reason)
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.AddClosureAsync(db, admin.UserId, DateTime.Today.AddDays(3), reason, null);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Give a reason for the closure.", result.Message);
    }

    [TestMethod]
    public async Task AddClosure_PastDateIsRejectedButTodayIsAllowed()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var past = await FacilityService.AddClosureAsync(db, admin.UserId, DateTime.Today.AddDays(-1), "Holiday", null);
        var today = await FacilityService.AddClosureAsync(db, admin.UserId, DateTime.Now, "Holiday", null);

        Assert.IsFalse(past.Success);
        Assert.AreEqual("A closure can't be in the past.", past.Message);
        Assert.IsTrue(today.Success, today.Message);
    }

    [TestMethod]
    public async Task AddClosure_StoresTheTrimmedReasonDateAndCreator()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db, "Alex Admin");
        var date = DateTime.Today.AddDays(5).AddHours(14);

        var result = await FacilityService.AddClosureAsync(db, admin.UserId, date, "  Staff day  ", null);

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Closure added.", result.Message);
        var closure = await NewContext().FacilityClosures.SingleAsync();
        Assert.AreEqual(date.Date, closure.Date);
        Assert.AreEqual("Staff day", closure.Reason);
        Assert.IsNull(closure.AmenityId);
        Assert.AreEqual("Alex Admin", closure.CreatedByName);

        var audit = await NewContext().AuditLogs.SingleAsync(a => a.Action == AuditActions.SettingChanged);
        Assert.AreEqual("FacilityClosure", audit.TargetType);
        Assert.AreEqual(date.ToString("yyyy-MM-dd"), audit.TargetId);
    }

    [TestMethod]
    public async Task AddClosure_LongReasonIsTruncatedTo200()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.AddClosureAsync(db, admin.UserId, DateTime.Today.AddDays(2), new string('x', 300), null);

        Assert.IsTrue(result.Success, result.Message);
        Assert.IsTrue((await NewContext().FacilityClosures.SingleAsync()).Reason.Length <= 200);
    }

    [TestMethod]
    public async Task AddClosure_DuplicateForTheSameScopeIsRejected()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var amenity = await PoliciesTestData.AddAmenityAsync(db);
        var date = DateTime.Today.AddDays(4);

        Assert.IsTrue((await FacilityService.AddClosureAsync(db, admin.UserId, date, "Holiday", null)).Success);
        var dupFacility = await FacilityService.AddClosureAsync(db, admin.UserId, date, "Again", null);
        var forAmenity = await FacilityService.AddClosureAsync(db, admin.UserId, date, "Pool repairs", amenity.AmenityId);
        var dupAmenity = await FacilityService.AddClosureAsync(db, admin.UserId, date, "Again", amenity.AmenityId);

        Assert.AreEqual("That date is already closed.", dupFacility.Message);
        Assert.IsTrue(forAmenity.Success);
        Assert.AreEqual("That date is already closed.", dupAmenity.Message);
        Assert.AreEqual(2, await NewContext().FacilityClosures.CountAsync());
    }

    [TestMethod]
    public async Task RemoveClosure_NonAdminIsDenied()
    {
        await using var db = NewContext();
        var manager = await PoliciesTestData.AddManagerAsync(db);
        var closure = await PoliciesTestData.AddClosureAsync(db, DateTime.Today.AddDays(2));

        var result = await FacilityService.RemoveClosureAsync(db, manager.UserId, closure.ClosureId);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(1, await NewContext().FacilityClosures.CountAsync());
    }

    [TestMethod]
    public async Task RemoveClosure_MissingClosureIsReported()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);

        var result = await FacilityService.RemoveClosureAsync(db, admin.UserId, 987654);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("That closure no longer exists.", result.Message);
    }

    [TestMethod]
    public async Task RemoveClosure_DeletesTheRowAndAudits()
    {
        await using var db = NewContext();
        var admin = await PoliciesTestData.AddAdminAsync(db);
        var closure = await PoliciesTestData.AddClosureAsync(db, DateTime.Today.AddDays(2), null, "Holiday");

        var result = await FacilityService.RemoveClosureAsync(db, admin.UserId, closure.ClosureId);

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Closure removed.", result.Message);
        Assert.AreEqual(0, await NewContext().FacilityClosures.CountAsync());
        var audit = await NewContext().AuditLogs.SingleAsync(a => a.Action == AuditActions.SettingChanged);
        Assert.AreEqual(closure.ClosureId.ToString(), audit.TargetId);
        StringAssert.Contains(audit.Summary, "Holiday");
    }
}
