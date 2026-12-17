using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;
using static WCTests.Scheduling.SchedulingTestData;

namespace WCTests.Scheduling;

[TestClass]
public class ScheduleServiceTests : DbTestBase
{
    private async Task<(Staff Manager, Staff Instructor, ServiceCatalog Program)> SetupAsync()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var instructor = await AddInstructorAsync(db, "Ingrid");
        var program = await AddProgramAsync(db, "Yoga");
        return (manager, instructor, program);
    }

    private static ProgramInput ProgramInputFor(
        int? id = null, string name = "Spin", string description = "A spinning class", decimal price = 20m, int ageMin = 0,
        int ageMax = 99, int tier = 0, string? qualifications = null, bool available = true) =>
        new(id, name, description, price, ageMin, ageMax, tier, qualifications, available);

    // ---- Permissions and lists --------------------------------------------------------------------------

    [TestMethod]
    public async Task CanManageAsync_ManagerAndAdministratorCan_OthersCannot()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var admin = await AddAdminAsync(db);
        var trainer = await AddTrainerAsync(db);

        Assert.IsTrue(await ScheduleService.CanManageAsync(db, manager.UserId));
        Assert.IsTrue(await ScheduleService.CanManageAsync(db, admin.UserId));
        Assert.IsFalse(await ScheduleService.CanManageAsync(db, trainer.UserId));
        Assert.IsFalse(await ScheduleService.CanManageAsync(db, 99999));
    }

    [TestMethod]
    public async Task GetInstructorsAsync_ListsOnlyActiveTrainersAndInstructorsByName()
    {
        await using var db = NewContext();
        await AddStaffAsync(db, "Fitness Instructor", name: "Bob");
        await AddStaffAsync(db, "Personal Trainer", name: "Alice");
        await AddStaffAsync(db, "Personal Trainer", StaffStatus.Inactive, "Inactive One");
        await AddStaffAsync(db, "Personal Trainer", StaffStatus.OnLeave, "Leave One");
        await AddStaffAsync(db, RoleCatalog.Manager, name: "Manny");
        await AddStaffAsync(db, "Front Desk Associate", name: "Fran");

        var list = await ScheduleService.GetInstructorsAsync(db);

        CollectionAssert.AreEqual(new[] { "Alice", "Bob" }, list.Select(i => i.Name).ToList());
        Assert.AreEqual("Personal Trainer", list[0].Role);
    }

    [TestMethod]
    public async Task GetRoomsAsync_CombinesSessionRoomsAndEquipmentLocations_Distinctly()
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db);
        var program = await AddProgramAsync(db);
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 9), "Studio A");
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 11), "Studio B", cancelled: true);
        await AddClosingEquipmentAsync(db, "studio a");
        await AddClosingEquipmentAsync(db, "Pool");

        var rooms = await ScheduleService.GetRoomsAsync(db);

        CollectionAssert.AreEqual(new[] { "Pool", "Studio A", "Studio B" }, rooms);
    }

    [TestMethod]
    public async Task GetRoomsAsync_NothingKnown_IsEmpty()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await ScheduleService.GetRoomsAsync(db)).Count);
    }

    // ---- Programs ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveProgramAsync_NotAManager_IsRefusedAndAudited()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);

        var result = await ScheduleService.SaveProgramAsync(db, trainer.UserId, ProgramInputFor());

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "permission");
        await using var check = NewContext();
        Assert.AreEqual(0, await check.ServiceCatalogs.CountAsync());
        var denied = await check.AuditLogs.SingleAsync(a => a.Action == AuditActions.AccessDenied);
        StringAssert.Contains(denied.Summary, "change a program");
    }

    [TestMethod]
    public async Task SaveProgramAsync_NewProgram_IsCreatedWithTrimmedValuesAndPrice()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await ScheduleService.SaveProgramAsync(db, manager.UserId,
            ProgramInputFor(name: "  Spin  ", description: "  Fast  ", price: 12.5m, ageMin: 14, ageMax: 60, tier: 2, qualifications: "  CPR  ", available: false));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Program \"Spin\" created.", result.Message);
        Assert.IsNotNull(result.Id);
        await using var check = NewContext();
        var program = await check.ServiceCatalogs.SingleAsync();
        Assert.AreEqual(result.Id, program.ServiceId);
        Assert.AreEqual("Spin", program.ServiceName);
        Assert.AreEqual("Fast", program.Description);
        Assert.AreEqual(12.5m, program.Price);
        Assert.AreEqual(14, program.AgeMin);
        Assert.AreEqual(60, program.AgeMax);
        Assert.AreEqual(2, program.PrerequisiteTier);
        Assert.AreEqual("CPR", program.ProviderQualifications);
        Assert.IsFalse(program.IsAvailable);
        Assert.AreEqual(1, await AuditCountAsync(check, "ProgramCreated"));
    }

    [TestMethod]
    public async Task SaveProgramAsync_BlankQualifications_AreStoredAsNull()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(qualifications: "   "));

        await using var check = NewContext();
        Assert.IsNull((await check.ServiceCatalogs.SingleAsync()).ProviderQualifications);
    }

    [TestMethod]
    public async Task SaveProgramAsync_UpdateExisting_ChangesFieldsButKeepsThePrice()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var program = await AddProgramAsync(db, "Yoga", price: 30m);

        var result = await ScheduleService.SaveProgramAsync(db, manager.UserId,
            ProgramInputFor(program.ServiceId, "Yoga", "New description", price: 99m, tier: 3));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Program \"Yoga\" updated.", result.Message);
        Assert.AreEqual(program.ServiceId, result.Id);
        await using var check = NewContext();
        var saved = await check.ServiceCatalogs.SingleAsync();
        Assert.AreEqual("New description", saved.Description);
        Assert.AreEqual(3, saved.PrerequisiteTier);
        Assert.AreEqual(30m, saved.Price);
        Assert.AreEqual(1, await AuditCountAsync(check, "ProgramUpdated"));
    }

    [TestMethod]
    public async Task SaveProgramAsync_UpdateOfAMissingProgram_Fails()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(99999));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("That program no longer exists.", result.Message);
    }

    [TestMethod]
    public async Task SaveProgramAsync_DuplicateName_IsRejected_ButItsOwnNameIsFine()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var yoga = await AddProgramAsync(db, "Yoga");
        await AddProgramAsync(db, "Pilates");

        var duplicateNew = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "Yoga"));
        var duplicateOfOther = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(yoga.ServiceId, "Pilates"));
        var ownName = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(yoga.ServiceId, "Yoga"));

        Assert.IsFalse(duplicateNew.Success);
        StringAssert.Contains(duplicateNew.Message, "already exists");
        Assert.IsFalse(duplicateOfOther.Success);
        Assert.IsTrue(ownName.Success);
    }

    [TestMethod]
    [DataRow("a")]
    [DataRow("   ")]
    public async Task SaveProgramAsync_NameTooShort_IsRejected(string name)
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: name));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "program name");
    }

    [TestMethod]
    public async Task SaveProgramAsync_NameLengthBoundaries()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var tooLong = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: new string('n', 101)));
        var longest = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: new string('n', 100)));
        var shortest = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "ab"));

        Assert.IsFalse(tooLong.Success);
        Assert.IsTrue(longest.Success);
        Assert.IsTrue(shortest.Success);
    }

    [TestMethod]
    public async Task SaveProgramAsync_NullNameAndDescription_AreTreatedAsEmpty()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var noName = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: null!));
        var noDescription = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(description: null!));

        Assert.IsFalse(noName.Success);
        Assert.IsFalse(noDescription.Success);
        StringAssert.Contains(noDescription.Message, "description");
    }

    [TestMethod]
    public async Task SaveProgramAsync_DescriptionLengthBoundaries()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var tooShort = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(description: "x"));
        var tooLong = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "Long", description: new string('d', 501)));
        var longest = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "Longest", description: new string('d', 500)));

        Assert.IsFalse(tooShort.Success);
        Assert.IsFalse(tooLong.Success);
        Assert.IsTrue(longest.Success);
    }

    [TestMethod]
    [DataRow(-1, 50)]
    [DataRow(0, 121)]
    [DataRow(30, 20)]
    public async Task SaveProgramAsync_InvalidAgeRange_IsRejected(int min, int max)
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(ageMin: min, ageMax: max));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "age range");
    }

    [TestMethod]
    public async Task SaveProgramAsync_AgeRangeBoundaries_AreAllowed()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var wide = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "Wide", ageMin: 0, ageMax: 120));
        var single = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "Single", ageMin: 30, ageMax: 30));

        Assert.IsTrue(wide.Success);
        Assert.IsTrue(single.Success);
    }

    [TestMethod]
    [DataRow(-1, 10)]
    [DataRow(0, -0.01)]
    [DataRow(0, 1000000.01)]
    public async Task SaveProgramAsync_NegativeTierOrBadPrice_IsRejected(int tier, double price)
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(tier: tier, price: (decimal)price));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "tier and price");
    }

    [TestMethod]
    public async Task SaveProgramAsync_PriceBoundaries_AreAllowed()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var free = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "Free", price: 0m));
        var max = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(name: "Max", price: 1000000m));

        Assert.IsTrue(free.Success);
        Assert.IsTrue(max.Success);
    }

    [TestMethod]
    public async Task SaveProgramAsync_QualificationsTooLong_IsRejected()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await ScheduleService.SaveProgramAsync(db, manager.UserId, ProgramInputFor(qualifications: new string('q', 501)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "qualifications");
    }

    // ---- Previewing a session ---------------------------------------------------------------------------

    [TestMethod]
    public async Task PreviewAsync_ValidSession_HasNoConflicts()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("No conflicts.", result.Message);
        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("A")]
    public async Task PreviewAsync_RoomTooShort_IsAnError(string room)
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), room));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Choose a location");
    }

    [TestMethod]
    public async Task PreviewAsync_RoomTooLong_IsAnError()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), new string('r', 101)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Choose a location");
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-5)]
    [DataRow(1001)]
    public async Task PreviewAsync_CapacityOutOfRange_IsAnError(int capacity)
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), capacity: capacity));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "between 1 and 1000");
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(1000)]
    public async Task PreviewAsync_CapacityBoundaries_AreAllowed(int capacity)
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), capacity: capacity));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_CapacityBelowAlreadyRegistered_IsAnError_WhenEditing()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), capacity: 10, reserved: 5);

        var tooLow = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), capacity: 3, sessionId: session.SessionId));
        var equal = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), capacity: 5, sessionId: session.SessionId));

        Assert.IsFalse(tooLow.Success);
        StringAssert.Contains(tooLow.Message, "already registered");
        Assert.IsTrue(equal.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_UnknownProgram_IsAnError()
    {
        var (_, instructor, _) = await SetupAsync();
        await using var db = NewContext();
        var input = new SessionInput(null, 99999, instructor.UserId, "Studio A", Future(5, 10), Future(5, 11), 10);

        var result = await ScheduleService.PreviewAsync(db, input);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Choose a program");
    }

    [TestMethod]
    public async Task PreviewAsync_UnavailableProgram_IsAnError()
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db);
        var program = await AddProgramAsync(db, "Retired Class", available: false);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Retired Class is marked unavailable");
    }

    [TestMethod]
    public async Task PreviewAsync_EndNotAfterStart_StopsEarly()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var input = new SessionInput(null, program.ServiceId, instructor.UserId, "Studio A", Future(5, 10), Future(5, 10), 10);

        var result = await ScheduleService.PreviewAsync(db, input);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("The session must end after it starts.", result.Message);
    }

    [TestMethod]
    public async Task PreviewAsync_SessionLongerThanEightHours_IsAnError_ButEightIsFine()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var nine = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 6), hours: 9));
        var eight = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 6), hours: ScheduleService.MaxSessionHours));

        Assert.IsFalse(nine.Success);
        StringAssert.Contains(nine.Message, "longer than 8 hours");
        Assert.IsTrue(eight.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_StartInThePast_IsAnError_ForNewSessions()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(-1, 10)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "start in the future");
    }

    [TestMethod]
    public async Task PreviewAsync_ExistingPastSessionWithUnchangedTimes_IsNotFlaggedForItsStart()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(-1, 10));

        var unchanged = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(-1, 10), sessionId: session.SessionId));
        var moved = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(-1, 11), sessionId: session.SessionId));

        Assert.IsTrue(unchanged.Success);
        Assert.IsFalse(moved.Success);
        StringAssert.Contains(moved.Message, "start in the future");
    }

    [TestMethod]
    public async Task PreviewAsync_UnknownSessionId_IsTreatedAsANewSession()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), sessionId: 99999));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_OutsideOperatingHours_IsAnError_UnlessEnforcementIsOff()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await SetFacilityHoursAsync(db, 8, 20);

        var late = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 21)));
        var inside = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));
        await SetEnforceHoursAsync(db, false);
        var notEnforced = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 21)));

        Assert.IsFalse(late.Success);
        StringAssert.Contains(late.Message, "Studio A isn't open then");
        Assert.IsTrue(inside.Success);
        Assert.IsTrue(notEnforced.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_ShortRoomNameWhenClosed_BlamesTheFacility()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await SetFacilityHoursAsync(db, 8, 20);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 21), "A"));

        StringAssert.Contains(result.Message, "The facility isn't open then");
    }

    [TestMethod]
    public async Task PreviewAsync_RoomThatIsAnInactiveAmenity_IsClosed()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddAmenityAsync(db, "Pool", active: false);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), "Pool"));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Pool isn't open then");
        StringAssert.Contains(result.Message, "not in service");
    }

    [TestMethod]
    public async Task PreviewAsync_RoomClosedByBrokenEquipment_IsAnError()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddClosingEquipmentAsync(db, "Studio A");

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), "studio a"));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "closed because equipment");
    }

    [TestMethod]
    public async Task PreviewAsync_UnknownInstructor_IsAnError()
    {
        var (_, _, program) = await SetupAsync();
        await using var db = NewContext();
        var input = new SessionInput(null, program.ServiceId, 99999, "Studio A", Future(5, 10), Future(5, 11), 10);

        var result = await ScheduleService.PreviewAsync(db, input);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Choose an instructor");
    }

    [TestMethod]
    [DataRow(StaffStatus.Inactive, "inactive")]
    [DataRow(StaffStatus.OnLeave, "on leave")]
    public async Task PreviewAsync_InstructorNotActive_IsAnError(StaffStatus status, string text)
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db, "Ingrid", status);
        var program = await AddProgramAsync(db);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, $"Ingrid is {text}");
    }

    [TestMethod]
    public async Task PreviewAsync_InstructorWhoIsNotATrainerOrInstructor_IsAnError()
    {
        await using var db = NewContext();
        var frontDesk = await AddFrontDeskAsync(db, "Fran");
        var program = await AddProgramAsync(db);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, frontDesk, Future(5, 10)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Fran is a Front Desk Associate, not a trainer or instructor");
    }

    [TestMethod]
    public async Task PreviewAsync_TrainerRole_CanLeadASession()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var program = await AddProgramAsync(db);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, trainer, Future(5, 10)));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_RoomAlreadyBooked_IsAnError_NamingTheOtherSession()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var other = await AddInstructorAsync(db);
        await AddSessionAsync(db, program.ServiceId, other.UserId, Future(5, 10), "Studio A", hours: 2);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 11), "studio a"));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "studio a is already booked for Yoga");
        Assert.IsFalse(result.Message.Contains("is already leading"));
    }

    [TestMethod]
    public async Task PreviewAsync_InstructorAlreadyLeadingElsewhere_IsAnError()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), "Studio B");

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), "Studio A"));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Ingrid is already leading Yoga");
        Assert.IsFalse(result.Message.Contains("is already booked"));
    }

    [TestMethod]
    public async Task PreviewAsync_RoomAndInstructorBothClash_ReportsBoth()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), "Studio A");

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), "Studio A"));

        StringAssert.Contains(result.Message, "is already booked for");
        StringAssert.Contains(result.Message, "is already leading");
    }

    [TestMethod]
    public async Task PreviewAsync_ClashWithAProgramThatNoLongerExists_UsesAGenericLabel()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddSessionAsync(db, 99999, instructor.UserId, Future(5, 10), "Studio B");

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), "Studio A"));

        StringAssert.Contains(result.Message, "another session");
    }

    [TestMethod]
    public async Task PreviewAsync_BackToBackCancelledOrDifferentDaySessions_DoNotClash()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 9), "Studio A");
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 11), "Studio A", cancelled: true);
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(6, 10), "Studio A");

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10), "Studio A"));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_EditingASession_DoesNotClashWithItself()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10, 30), sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_InstructorWithAScheduledAppointment_IsAnError()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);
        var program = await AddProgramAsync(db);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(5, 10, 30), 60);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, trainer, Future(5, 10)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "has a training appointment then");
    }

    [TestMethod]
    public async Task PreviewAsync_CancelledOrAlreadyEndedAppointments_AreIgnored()
    {
        await using var db = NewContext();
        var trainer = await AddTrainerAsync(db);
        var member = await AddMemberAsync(db);
        var program = await AddProgramAsync(db);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(5, 10), 60, TrainerAppointmentStatus.Cancelled);
        await AddAppointmentAsync(db, member.UserId, trainer.UserId, Future(5, 9), 60);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, trainer, Future(5, 10)));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_InstructorWithShiftsButNoneCoveringTheSession_GetsAWarning()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddShiftAsync(db, instructor.UserId, Future(6, 9), Future(6, 17), instructor.Role);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Warnings.Single(), "none that covers this session");
    }

    [TestMethod]
    public async Task PreviewAsync_InstructorWithACoveringShiftOrNoShifts_GetsNoWarning()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var noShifts = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));
        await AddShiftAsync(db, instructor.UserId, Future(5, 8), Future(5, 18), instructor.Role);
        var covered = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.AreEqual(0, noShifts.Warnings.Count);
        Assert.AreEqual(0, covered.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_ShiftWithoutTimes_DoesNotCountAsAShift()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddShiftAsync(db, instructor.UserId, Future(6, 9), Future(6, 9), instructor.Role);

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_InstructorMissingProgramQualifications_GetsAWarning()
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db, "Ingrid");
        var program = await AddProgramAsync(db, "Aquatics", qualifications: "CPR; Lifeguard");
        await AddCertificationAsync(db, instructor.UserId, "CPR certified");

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.IsTrue(result.Success);
        var warning = result.Warnings.Single();
        StringAssert.Contains(warning, "Ingrid doesn't meet the instructor qualifications for Aquatics");
        StringAssert.Contains(warning, "missing Lifeguard");
    }

    [TestMethod]
    public async Task PreviewAsync_InstructorWhoMeetsQualifications_GetsNoWarning()
    {
        await using var db = NewContext();
        var instructor = await AddStaffAsync(db, "Fitness Instructor", certification: "CPR and Lifeguard");
        var program = await AddProgramAsync(db, "Aquatics", qualifications: "CPR, Lifeguard");

        var result = await ScheduleService.PreviewAsync(db, SessionFor(program, instructor, Future(5, 10)));

        Assert.AreEqual(0, result.Warnings.Count);
    }

    // ---- Saving a session -------------------------------------------------------------------------------

    [TestMethod]
    public async Task SaveSessionAsync_NotAManager_IsRefused_ForBothCreateAndChange()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var create = await ScheduleService.SaveSessionAsync(db, instructor.UserId, SessionFor(program, instructor, Future(6, 10)));
        var change = await ScheduleService.SaveSessionAsync(db, instructor.UserId, SessionFor(program, instructor, Future(5, 11), sessionId: session.SessionId));

        Assert.IsFalse(create.Success);
        Assert.IsFalse(change.Success);
        await using var check = NewContext();
        Assert.AreEqual(1, await check.ProgramSessions.CountAsync());
        var summaries = (await check.AuditLogs.Where(a => a.Action == AuditActions.AccessDenied).ToListAsync()).Select(a => a.Summary).ToList();
        Assert.AreEqual(2, summaries.Count);
        Assert.IsTrue(summaries.Any(s => s.Contains("schedule a session")));
        Assert.IsTrue(summaries.Any(s => s.Contains("change a session")));
    }

    [TestMethod]
    public async Task SaveSessionAsync_NewSession_IsCreatedNotifiedAndAudited()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId, SessionFor(program, instructor, Future(5, 10), "  Studio A  ", capacity: 12));

        Assert.IsTrue(result.Success);
        StringAssert.StartsWith(result.Message, "Yoga scheduled for");
        Assert.IsNotNull(result.Id);
        await using var check = NewContext();
        var session = await check.ProgramSessions.SingleAsync();
        Assert.AreEqual(result.Id, session.SessionId);
        Assert.AreEqual("Studio A", session.RoomLocation);
        Assert.AreEqual(12, session.MaxCapacity);
        Assert.AreEqual(0, session.ReservedCount);
        Assert.AreEqual(instructor.UserId, session.InstructorId);
        Assert.AreEqual(program.ServiceId, session.ServiceId);
        Assert.AreEqual("New class assigned", (await NotificationsForAsync(check, instructor.UserId)).Single().Subject);
        Assert.AreEqual(AuditSeverity.Info, (await check.AuditLogs.SingleAsync(a => a.Action == "SessionScheduled")).Severity);
    }

    [TestMethod]
    public async Task SaveSessionAsync_NewSessionWithWarnings_IsSavedAndAuditedAsAWarning()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddShiftAsync(db, instructor.UserId, Future(6, 9), Future(6, 17), instructor.Role);

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId, SessionFor(program, instructor, Future(5, 10)));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(1, result.Warnings.Count);
        await using var check = NewContext();
        var audit = await check.AuditLogs.SingleAsync(a => a.Action == "SessionScheduled");
        Assert.AreEqual(AuditSeverity.Warning, audit.Severity);
        Assert.IsNotNull(audit.Details);
    }

    [TestMethod]
    public async Task SaveSessionAsync_InvalidSession_SavesNothing()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId, SessionFor(program, instructor, Future(-2, 10)));

        Assert.IsFalse(result.Success);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.ProgramSessions.CountAsync());
        Assert.AreEqual(0, (await NotificationsForAsync(check, instructor.UserId)).Count);
    }

    [TestMethod]
    public async Task SaveSessionAsync_MissingOrCancelledSession_CannotBeChanged()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var cancelled = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), cancelled: true);

        var missing = await ScheduleService.SaveSessionAsync(db, manager.UserId, SessionFor(program, instructor, Future(5, 10), sessionId: 99999));
        var hidden = await ScheduleService.SaveSessionAsync(db, manager.UserId, SessionFor(program, instructor, Future(5, 10), sessionId: cancelled.SessionId));

        Assert.IsFalse(missing.Success);
        StringAssert.Contains(missing.Message, "no longer exists or was cancelled");
        Assert.IsFalse(hidden.Success);
    }

    [TestMethod]
    public async Task SaveSessionAsync_SessionThatAlreadyStarted_CannotBeChanged()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(-1, 10));

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId, SessionFor(program, instructor, Future(5, 10), sessionId: session.SessionId));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "already started");
    }

    [TestMethod]
    public async Task SaveSessionAsync_NothingChanged_SaysSoAndKeepsTheSession()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), "Studio A", capacity: 10);

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 10), "studio a", capacity: 10, sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Nothing changed.", result.Message);
        Assert.AreEqual(session.SessionId, result.Id);
        await using var check = NewContext();
        Assert.AreEqual(0, await AuditCountAsync(check, "SessionUpdated"));
        Assert.AreEqual("Studio A", (await check.ProgramSessions.SingleAsync()).RoomLocation);
    }

    [TestMethod]
    public async Task SaveSessionAsync_ChangingTheProgram_IsRejected()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var other = await AddProgramAsync(db, "Pilates");
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId, SessionFor(other, instructor, Future(5, 10), sessionId: session.SessionId));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "program can't be changed");
        await using var check = NewContext();
        Assert.AreEqual(program.ServiceId, (await check.ProgramSessions.SingleAsync()).ServiceId);
    }

    [TestMethod]
    public async Task SaveSessionAsync_TimeChange_NotifiesEveryActiveRegistrantAndTheInstructor()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), reserved: 1);
        var confirmed = await AddMemberAsync(db);
        var waitlisted = await AddMemberAsync(db);
        var cancelled = await AddMemberAsync(db);
        await AddReservationAsync(db, confirmed.UserId, session.SessionId);
        await AddReservationAsync(db, waitlisted.UserId, session.SessionId, ReservationStatus.Waitlisted);
        await AddReservationAsync(db, cancelled.UserId, session.SessionId, ReservationStatus.Cancelled);

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 14), sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "2 registered members notified");
        await using var check = NewContext();
        Assert.AreEqual(Future(5, 14), (await check.ProgramSessions.SingleAsync()).StartTime);
        Assert.AreEqual("Schedule change: Yoga", (await NotificationsForAsync(check, confirmed.UserId)).Single().Subject);
        Assert.AreEqual(1, (await NotificationsForAsync(check, waitlisted.UserId)).Count);
        Assert.AreEqual(0, (await NotificationsForAsync(check, cancelled.UserId)).Count);
        Assert.AreEqual("Class schedule changed", (await NotificationsForAsync(check, instructor.UserId)).Single().Subject);
        Assert.AreEqual(1, await AuditCountAsync(check, "SessionUpdated"));
    }

    [TestMethod]
    public async Task SaveSessionAsync_RoomChange_NotifiesASingleRegistrantInTheSingular()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), "Studio A", reserved: 1);
        var member = await AddMemberAsync(db);
        await AddReservationAsync(db, member.UserId, session.SessionId);

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 10), "Studio B", sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "room Studio A");
        StringAssert.Contains(result.Message, "1 registered member notified");
        Assert.IsFalse(result.Message.Contains("members notified"));
    }

    [TestMethod]
    public async Task SaveSessionAsync_CapacityOnlyChange_NotifiesNobody()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), capacity: 10, reserved: 1);
        var member = await AddMemberAsync(db);
        await AddReservationAsync(db, member.UserId, session.SessionId);

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 10), capacity: 5, sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "capacity 10");
        Assert.IsFalse(result.Message.Contains("notified"));
        await using var check = NewContext();
        Assert.AreEqual(5, (await check.ProgramSessions.SingleAsync()).MaxCapacity);
        Assert.AreEqual(0, (await check.Notifications.CountAsync()));
    }

    [TestMethod]
    public async Task SaveSessionAsync_CapacityBelowRegistered_IsRejected()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), capacity: 10, reserved: 6);

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 10), capacity: 5, sessionId: session.SessionId));

        Assert.IsFalse(result.Success);
        await using var check = NewContext();
        Assert.AreEqual(10, (await check.ProgramSessions.SingleAsync()).MaxCapacity);
    }

    [TestMethod]
    public async Task SaveSessionAsync_InstructorChange_TellsBothInstructors()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var replacement = await AddInstructorAsync(db, "Rae");
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, replacement, Future(5, 10), sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "instructor changed");
        await using var check = NewContext();
        Assert.AreEqual(replacement.UserId, (await check.ProgramSessions.SingleAsync()).InstructorId);
        Assert.AreEqual("Class reassigned", (await NotificationsForAsync(check, instructor.UserId)).Single().Subject);
        Assert.AreEqual("New class assigned", (await NotificationsForAsync(check, replacement.UserId)).Single().Subject);
    }

    [TestMethod]
    public async Task SaveSessionAsync_RaisingCapacity_MovesWaitlistedMembersIn()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), capacity: 1, reserved: 1);
        var first = await AddMemberAsync(db);
        var second = await AddMemberAsync(db);
        var third = await AddMemberAsync(db);
        await AddReservationAsync(db, first.UserId, session.SessionId);
        var early = await AddReservationAsync(db, second.UserId, session.SessionId, ReservationStatus.Waitlisted, DateTime.UtcNow.AddHours(-2));
        var late = await AddReservationAsync(db, third.UserId, session.SessionId, ReservationStatus.Waitlisted, DateTime.UtcNow.AddHours(-1));

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 10), capacity: 2, sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "1 moved off the waitlist");
        await using var check = NewContext();
        Assert.AreEqual(2, (await check.ProgramSessions.SingleAsync()).ReservedCount);
        Assert.AreEqual(ReservationStatus.Confirmed, (await check.Reservations.SingleAsync(r => r.ReservationId == early.ReservationId)).Status);
        Assert.AreEqual(ReservationStatus.Waitlisted, (await check.Reservations.SingleAsync(r => r.ReservationId == late.ReservationId)).Status);
        Assert.AreEqual("A spot opened up: Yoga", (await NotificationsForAsync(check, second.UserId)).Single().Subject);
    }

    [TestMethod]
    public async Task SaveSessionAsync_RaisingCapacityWithNobodyWaiting_PromotesNobody()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), capacity: 1, reserved: 1);

        var result = await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 10), capacity: 5, sessionId: session.SessionId));

        Assert.IsTrue(result.Success);
        Assert.IsFalse(result.Message.Contains("waitlist"));
        await using var check = NewContext();
        Assert.AreEqual(1, (await check.ProgramSessions.SingleAsync()).ReservedCount);
    }

    [TestMethod]
    public async Task SaveSessionAsync_RaisingCapacity_SkipsInactiveWaitlistedMembers()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), capacity: 1, reserved: 1);
        var lapsed = await AddMemberAsync(db, MemberMembershipStatus.Inactive);
        var reservation = await AddReservationAsync(db, lapsed.UserId, session.SessionId, ReservationStatus.Waitlisted);

        await ScheduleService.SaveSessionAsync(db, manager.UserId,
            SessionFor(program, instructor, Future(5, 10), capacity: 3, sessionId: session.SessionId));

        await using var check = NewContext();
        Assert.AreEqual(ReservationStatus.Waitlisted, (await check.Reservations.SingleAsync(r => r.ReservationId == reservation.ReservationId)).Status);
    }

    // ---- Cancelling a session ---------------------------------------------------------------------------

    [TestMethod]
    public async Task CancelSessionAsync_NotAManager_IsRefused()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var result = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), instructor.UserId, session.SessionId, "Instructor is ill");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "permission");
        await using var check = NewContext();
        Assert.IsFalse((await check.ProgramSessions.SingleAsync()).IsCancelled);
    }

    [TestMethod]
    [DataRow("abcd")]
    [DataRow("    ")]
    [DataRow(null)]
    public async Task CancelSessionAsync_ReasonTooShort_IsRejected(string? reason)
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var result = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, session.SessionId, reason!);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "5");
    }

    [TestMethod]
    public async Task CancelSessionAsync_ReasonLengthBoundaries()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var first = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));
        var second = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(6, 10));

        var tooLong = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, first.SessionId, new string('x', 301));
        var longest = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, second.SessionId, new string('x', 300));

        Assert.IsFalse(tooLong.Success);
        Assert.IsTrue(longest.Success);
    }

    [TestMethod]
    public async Task CancelSessionAsync_MissingOrAlreadyCancelledSession_IsRejected()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var cancelled = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), cancelled: true);

        var missing = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, 99999, "Not needed");
        var again = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, cancelled.SessionId, "Not needed");

        Assert.IsFalse(missing.Success);
        Assert.IsFalse(again.Success);
        StringAssert.Contains(again.Message, "no longer exists or was already cancelled");
    }

    [TestMethod]
    public async Task CancelSessionAsync_SessionThatAlreadyStarted_IsRejected()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(-1, 10));

        var result = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, session.SessionId, "Not needed");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "already started");
    }

    [TestMethod]
    public async Task CancelSessionAsync_SessionWithNobodyRegistered_IsFlaggedCancelled()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var result = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, session.SessionId, "  Room flooded  ");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Yoga cancelled. 0 registrations cancelled and notified.", result.Message);
        Assert.AreEqual(session.SessionId, result.Id);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.ProgramSessions.CountAsync());
        var saved = await check.ProgramSessions.IgnoreQueryFilters().SingleAsync();
        Assert.IsTrue(saved.IsCancelled);
        Assert.AreEqual("Room flooded", saved.CancellationReason);
        Assert.IsNotNull(saved.CancelledAt);
        Assert.AreEqual(0, saved.ReservedCount);
        Assert.AreEqual("Class cancelled", (await NotificationsForAsync(check, instructor.UserId)).Single().Subject);
        Assert.AreEqual(AuditSeverity.Warning, (await check.AuditLogs.SingleAsync(a => a.Action == "SessionCancelled")).Severity);
    }

    [TestMethod]
    public async Task CancelSessionAsync_SingleRegistrant_UsesTheSingularForm()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), reserved: 1);
        var member = await AddMemberAsync(db);
        await AddReservationAsync(db, member.UserId, session.SessionId);

        var result = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, session.SessionId, "Instructor ill");

        Assert.AreEqual("Yoga cancelled. 1 registration cancelled and notified.", result.Message);
    }

    [TestMethod]
    public async Task CancelSessionAsync_CancelsRegistrations_ClearsUnpaidCharges_AndRefundsPaidOnes()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), reserved: 2);
        var payer = await AddMemberAsync(db);
        var waiter = await AddMemberAsync(db);
        var freeLoader = await AddMemberAsync(db);
        var alreadyGone = await AddMemberAsync(db);
        var paidReservation = await AddReservationAsync(db, payer.UserId, session.SessionId);
        var waitReservation = await AddReservationAsync(db, waiter.UserId, session.SessionId, ReservationStatus.Waitlisted);
        var plainReservation = await AddReservationAsync(db, freeLoader.UserId, session.SessionId);
        var goneReservation = await AddReservationAsync(db, alreadyGone.UserId, session.SessionId, ReservationStatus.Cancelled);
        var paid = await AddChargeAsync(db, payer.UserId, paidReservation.ReservationId, BillingPaymentStatus.Paid, 25m);
        var pending = await AddChargeAsync(db, waiter.UserId, waitReservation.ReservationId, BillingPaymentStatus.Pending, 25m);
        var gateway = new SchedulingGateway();

        var result = await ScheduleService.CancelSessionAsync(db, gateway, manager.UserId, session.SessionId, "Instructor is ill");

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "3 registrations cancelled and notified");
        StringAssert.Contains(result.Message, "1 payment refunded.");
        Assert.AreEqual(1, gateway.Refunds.Count);
        Assert.AreEqual(25m, gateway.Refunds[0].Amount);
        await using var check = NewContext();
        foreach (var id in new[] { paidReservation.ReservationId, waitReservation.ReservationId, plainReservation.ReservationId, goneReservation.ReservationId })
        {
            Assert.AreEqual(ReservationStatus.Cancelled, (await check.Reservations.SingleAsync(r => r.ReservationId == id)).Status);
        }

        var paidSaved = await check.BillingRecords.SingleAsync(b => b.TransactionId == paid.TransactionId);
        Assert.AreEqual(BillingPaymentStatus.Refunded, paidSaved.PaymentStatus);
        Assert.AreEqual(25m, paidSaved.RefundedAmount);
        var pendingSaved = await check.BillingRecords.SingleAsync(b => b.TransactionId == pending.TransactionId);
        Assert.AreEqual(BillingPaymentStatus.Waived, pendingSaved.PaymentStatus);
        Assert.AreEqual(-25m, pendingSaved.AdjustedAmount);
        var payerNotice = (await NotificationsForAsync(check, payer.UserId)).First(n => n.Subject.StartsWith("Class cancelled"));
        StringAssert.Contains(payerNotice.Body, "being refunded");
        var plainNotice = (await NotificationsForAsync(check, freeLoader.UserId)).Single();
        Assert.IsFalse(plainNotice.Body.Contains("being refunded"));
        Assert.AreEqual(1, await AuditCountAsync(check, "SessionCancelled"));
    }

    [TestMethod]
    public async Task CancelSessionAsync_TwoPaidRegistrations_UsesThePluralForm()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), reserved: 2);
        var gateway = new SchedulingGateway();
        for (var i = 0; i < 2; i++)
        {
            var member = await AddMemberAsync(db);
            var reservation = await AddReservationAsync(db, member.UserId, session.SessionId);
            await AddChargeAsync(db, member.UserId, reservation.ReservationId, BillingPaymentStatus.Paid);
        }

        var result = await ScheduleService.CancelSessionAsync(db, gateway, manager.UserId, session.SessionId, "Instructor ill");

        StringAssert.Contains(result.Message, "2 registrations cancelled");
        StringAssert.Contains(result.Message, "2 payments refunded.");
        Assert.AreEqual(2, gateway.Refunds.Count);
    }

    [TestMethod]
    public async Task CancelSessionAsync_GatewayRefusesTheRefund_ReportsItAsOutstanding()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), reserved: 1);
        var member = await AddMemberAsync(db);
        var reservation = await AddReservationAsync(db, member.UserId, session.SessionId);
        var paid = await AddChargeAsync(db, member.UserId, reservation.ReservationId, BillingPaymentStatus.Paid);
        var gateway = new SchedulingGateway { RefundSucceeds = false };

        var result = await ScheduleService.CancelSessionAsync(db, gateway, manager.UserId, session.SessionId, "Instructor ill");

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "1 paid registration still needs a refund");
        Assert.IsFalse(result.Message.Contains("refunded."));
        await using var check = NewContext();
        var saved = await check.BillingRecords.SingleAsync(b => b.TransactionId == paid.TransactionId);
        Assert.AreEqual(BillingPaymentStatus.Paid, saved.PaymentStatus);
        Assert.AreEqual(0m, saved.RefundedAmount);
        Assert.IsTrue((await check.ProgramSessions.IgnoreQueryFilters().SingleAsync()).IsCancelled);
    }

    [TestMethod]
    public async Task CancelSessionAsync_TwoFailedRefunds_UsesThePluralForm()
    {
        var (manager, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), reserved: 2);
        for (var i = 0; i < 2; i++)
        {
            var member = await AddMemberAsync(db);
            var reservation = await AddReservationAsync(db, member.UserId, session.SessionId);
            await AddChargeAsync(db, member.UserId, reservation.ReservationId, BillingPaymentStatus.Paid);
        }

        var result = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway { RefundSucceeds = false }, manager.UserId, session.SessionId, "Instructor ill");

        StringAssert.Contains(result.Message, "2 paid registrations still need a refund");
    }

    [TestMethod]
    public async Task CancelSessionAsync_ProgramRecordGone_UsesAGenericName()
    {
        var (manager, instructor, _) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, 99999, instructor.UserId, Future(5, 10));

        var result = await ScheduleService.CancelSessionAsync(db, new SchedulingGateway(), manager.UserId, session.SessionId, "Instructor ill");

        Assert.IsTrue(result.Success);
        StringAssert.StartsWith(result.Message, "Session cancelled.");
    }

    // ---- Reading sessions -------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetSessionsAsync_NoSessions_ReturnsEmpty()
    {
        await using var db = NewContext();

        Assert.AreEqual(0, (await ScheduleService.GetSessionsAsync(db, Future(0, 0), null, true)).Count);
    }

    [TestMethod]
    public async Task GetSessionsAsync_FiltersByRangeAndCancellation_OrderedByStart()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(7, 10));
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(6, 10), cancelled: true);
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(-5, 10));
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(20, 10));

        var active = await ScheduleService.GetSessionsAsync(db, Future(0, 0), Future(10, 0), false);
        var withCancelled = await ScheduleService.GetSessionsAsync(db, Future(0, 0), Future(10, 0), true);
        var openEnded = await ScheduleService.GetSessionsAsync(db, Future(0, 0), null, false);

        Assert.AreEqual(2, active.Count);
        Assert.IsTrue(active[0].Session.StartTime < active[1].Session.StartTime);
        Assert.AreEqual(3, withCancelled.Count);
        Assert.IsTrue(withCancelled.Any(r => r.Session.IsCancelled));
        Assert.AreEqual(3, openEnded.Count);
    }

    [TestMethod]
    public async Task GetSessionsAsync_RangeEdges_UseEndAtOrAfterFromAndStartBeforeTo()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var endsExactlyAtFrom = await ScheduleService.GetSessionsAsync(db, Future(5, 11), null, false);
        var startsExactlyAtTo = await ScheduleService.GetSessionsAsync(db, Future(0, 0), Future(5, 10), false);

        Assert.AreEqual(1, endsExactlyAtFrom.Count);
        Assert.AreEqual(0, startsExactlyAtTo.Count);
    }

    [TestMethod]
    public async Task GetSessionsAsync_CountsConfirmedAndWaitlistedAndNamesTheProgramAndInstructor()
    {
        var (_, instructor, program) = await SetupAsync();
        await using var db = NewContext();
        var session = await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), reserved: 2);
        for (var i = 0; i < 2; i++)
        {
            await AddReservationAsync(db, (await AddMemberAsync(db)).UserId, session.SessionId);
        }

        await AddReservationAsync(db, (await AddMemberAsync(db)).UserId, session.SessionId, ReservationStatus.Waitlisted);
        await AddReservationAsync(db, (await AddMemberAsync(db)).UserId, session.SessionId, ReservationStatus.Cancelled);

        var row = (await ScheduleService.GetSessionsAsync(db, Future(0, 0), null, false)).Single();

        Assert.AreEqual("Yoga", row.ProgramName);
        Assert.AreEqual("Ingrid", row.InstructorName);
        Assert.AreEqual(2, row.Confirmed);
        Assert.AreEqual(1, row.Waitlisted);
        Assert.AreEqual(0, row.Warnings.Count);
    }

    [TestMethod]
    public async Task GetSessionsAsync_MissingProgramAndInstructor_ShowPlaceholders()
    {
        await using var db = NewContext();
        await AddSessionAsync(db, 99999, 88888, Future(5, 10));

        var row = (await ScheduleService.GetSessionsAsync(db, Future(0, 0), null, false)).Single();

        Assert.AreEqual("Unknown program", row.ProgramName);
        Assert.AreEqual("Unassigned", row.InstructorName);
        Assert.AreEqual(0, row.Warnings.Count);
    }

    [TestMethod]
    [DataRow(StaffStatus.Inactive, "inactive")]
    [DataRow(StaffStatus.OnLeave, "on leave")]
    public async Task GetSessionsAsync_InstructorNotActive_GetsAReassignWarning(StaffStatus status, string text)
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db, "Ingrid", status);
        var program = await AddProgramAsync(db);
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var row = (await ScheduleService.GetSessionsAsync(db, Future(0, 0), null, false)).Single();

        StringAssert.Contains(row.Warnings.Single(), $"Ingrid is {text}; reassign this session.");
    }

    [TestMethod]
    public async Task GetSessionsAsync_InstructorMissingQualifications_GetsAWarning()
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db);
        var program = await AddProgramAsync(db, qualifications: "CPR, Lifeguard");
        await AddCertificationAsync(db, instructor.UserId, "CPR");
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10));

        var row = (await ScheduleService.GetSessionsAsync(db, Future(0, 0), null, false)).Single();

        Assert.AreEqual("Instructor missing: Lifeguard.", row.Warnings.Single());
    }

    [TestMethod]
    public async Task GetSessionsAsync_CancelledSessions_GetNoWarnings()
    {
        await using var db = NewContext();
        var instructor = await AddInstructorAsync(db, status: StaffStatus.Inactive);
        var program = await AddProgramAsync(db, qualifications: "CPR");
        await AddSessionAsync(db, program.ServiceId, instructor.UserId, Future(5, 10), cancelled: true);

        var row = (await ScheduleService.GetSessionsAsync(db, Future(0, 0), null, true)).Single();

        Assert.AreEqual(0, row.Warnings.Count);
        Assert.IsTrue(row.Session.IsCancelled);
    }
}
