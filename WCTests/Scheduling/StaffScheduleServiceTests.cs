using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;
using static WCTests.Scheduling.SchedulingTestData;

namespace WCTests.Scheduling;

[TestClass]
public class StaffScheduleHelpersTests
{
    [TestMethod]
    public void SplitRequirements_Null_ReturnsEmpty()
    {
        Assert.AreEqual(0, StaffScheduleService.SplitRequirements(null).Count);
        Assert.AreEqual(0, StaffScheduleService.SplitRequirements("  , ;\n").Count);
    }

    [TestMethod]
    public void SplitRequirements_SplitsOnCommaSemicolonAndNewlines_TrimsAndDeduplicates()
    {
        var result = StaffScheduleService.SplitRequirements(" CPR, First Aid;AED\r\nBLS\ncpr ,  ");

        CollectionAssert.AreEqual(new[] { "CPR", "First Aid", "AED", "BLS" }, result.ToList());
    }

    [TestMethod]
    public void Gaps_NothingRequired_HasNoGaps()
    {
        Assert.AreEqual(0, StaffScheduleService.Gaps(Array.Empty<string>(), Array.Empty<HeldCertification>(), DateTime.Today).Count);
    }

    [TestMethod]
    public void Gaps_RequirementNotHeld_IsListedByName()
    {
        var gaps = StaffScheduleService.Gaps(new[] { "CPR" }, new[] { new HeldCertification("Lifeguard", null) }, DateTime.Today);

        CollectionAssert.AreEqual(new[] { "CPR" }, gaps.ToList());
    }

    [TestMethod]
    public void Gaps_MatchesBySubstringIgnoringCase()
    {
        var gaps = StaffScheduleService.Gaps(new[] { "cpr" }, new[] { new HeldCertification("Adult CPR and AED", null) }, DateTime.Today);

        Assert.AreEqual(0, gaps.Count);
    }

    [TestMethod]
    public void Gaps_ExpiredCertification_ShowsTheExpiryDate()
    {
        var expires = new DateTime(2030, 3, 3);

        var gaps = StaffScheduleService.Gaps(new[] { "CPR" }, new[] { new HeldCertification("CPR", expires) }, new DateTime(2030, 3, 4, 9, 0, 0));

        CollectionAssert.AreEqual(new[] { $"CPR (expired {expires:MMM d, yyyy})" }, gaps.ToList());
    }

    [TestMethod]
    public void Gaps_CertificationExpiringOnTheShiftDay_StillCounts()
    {
        var gaps = StaffScheduleService.Gaps(new[] { "CPR" }, new[] { new HeldCertification("CPR", new DateTime(2030, 3, 3)) }, new DateTime(2030, 3, 3, 22, 0, 0));

        Assert.AreEqual(0, gaps.Count);
    }

    [TestMethod]
    public void Gaps_OneExpiredAndOneCurrentMatch_IsNotAGap()
    {
        var held = new[] { new HeldCertification("CPR old", new DateTime(2020, 1, 1)), new HeldCertification("CPR new", null) };

        Assert.AreEqual(0, StaffScheduleService.Gaps(new[] { "CPR" }, held, new DateTime(2030, 1, 1)).Count);
    }

    [TestMethod]
    public void Gaps_SeveralExpiredMatches_ReportTheLatestExpiry()
    {
        var held = new[] { new HeldCertification("CPR old", new DateTime(2020, 1, 1)), new HeldCertification("CPR newer", new DateTime(2022, 6, 1)) };

        var gaps = StaffScheduleService.Gaps(new[] { "CPR" }, held, new DateTime(2030, 1, 1));

        CollectionAssert.AreEqual(new[] { $"CPR (expired {new DateTime(2022, 6, 1):MMM d, yyyy})" }, gaps.ToList());
    }
}

[TestClass]
public class StaffScheduleServiceTests : DbTestBase
{
    // ---- Permissions ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task CanManageAsync_ManagerAndAdministratorCan_OthersCannot()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var admin = await AddAdminAsync(db);
        var trainer = await AddTrainerAsync(db);
        var frontDesk = await AddFrontDeskAsync(db);

        Assert.IsTrue(await StaffScheduleService.CanManageAsync(db, manager.UserId));
        Assert.IsTrue(await StaffScheduleService.CanManageAsync(db, admin.UserId));
        Assert.IsFalse(await StaffScheduleService.CanManageAsync(db, trainer.UserId));
        Assert.IsFalse(await StaffScheduleService.CanManageAsync(db, frontDesk.UserId));
        Assert.IsFalse(await StaffScheduleService.CanManageAsync(db, 99999));
    }

    [TestMethod]
    public async Task EveryWriteMethod_RefusesAUserWhoCannotManageSchedules_AndLogsIt()
    {
        await using var db = NewContext();
        var frontDesk = await AddFrontDeskAsync(db);
        var worker = await AddFrontDeskAsync(db);
        var shift = await AddShiftAsync(db, worker.UserId, Future(3, 9), Future(3, 13));
        var cert = await AddCertificationAsync(db, worker.UserId, "CPR");
        var requirement = await AddRequirementAsync(db, "Front Desk Associate", "CPR");
        var results = new List<ShiftResult>
        {
            await StaffScheduleService.SaveShiftAsync(db, frontDesk.UserId, ShiftFor(worker, Future(4, 9))),
            await StaffScheduleService.DeleteShiftAsync(db, frontDesk.UserId, shift.ScheduleId),
            await StaffScheduleService.AddCertificationAsync(db, frontDesk.UserId, worker.UserId, "AED", null, null),
            await StaffScheduleService.RemoveCertificationAsync(db, frontDesk.UserId, cert.CertificationId),
            await StaffScheduleService.AddRequirementAsync(db, frontDesk.UserId, "Manager", "Leadership"),
            await StaffScheduleService.RemoveRequirementAsync(db, frontDesk.UserId, requirement.RequirementId)
        };

        foreach (var result in results)
        {
            Assert.IsFalse(result.Success);
            StringAssert.Contains(result.Message, "permission");
        }

        await using var check = NewContext();
        Assert.AreEqual(1, await check.StaffSchedules.CountAsync());
        Assert.AreEqual(1, await check.StaffCertifications.CountAsync());
        Assert.AreEqual(1, await check.RoleRequirements.CountAsync());
        var denials = await check.AuditLogs.Where(a => a.Action == AuditActions.AccessDenied).ToListAsync();
        Assert.AreEqual(6, denials.Count);
        Assert.IsTrue(denials.All(d => !d.Succeeded));
    }

    // ---- Requirements and certifications ----------------------------------------------------------------

    [TestMethod]
    public async Task LoadHeldAsync_CombinesRecordedAndFreeTextCertifications()
    {
        await using var db = NewContext();
        var a = await AddStaffAsync(db, "Personal Trainer", certification: "  NASM  ");
        var b = await AddStaffAsync(db, "Personal Trainer", certification: "   ");
        var c = await AddStaffAsync(db, "Personal Trainer");
        await AddCertificationAsync(db, a.UserId, "CPR", new DateTime(2031, 1, 1));
        await AddCertificationAsync(db, c.UserId, "AED");

        var held = await StaffScheduleService.LoadHeldAsync(db, new[] { a.UserId, b.UserId, c.UserId, a.UserId, 99999 });

        Assert.AreEqual(4, held.Count);
        Assert.AreEqual(2, held[a.UserId].Count);
        Assert.IsTrue(held[a.UserId].Any(h => h.Name == "NASM" && h.ExpiresOn is null));
        Assert.IsTrue(held[a.UserId].Any(h => h.Name == "CPR" && h.ExpiresOn == new DateTime(2031, 1, 1)));
        Assert.AreEqual(0, held[b.UserId].Count);
        Assert.AreEqual("AED", held[c.UserId].Single().Name);
        Assert.AreEqual(0, held[99999].Count);
    }

    [TestMethod]
    public async Task LoadHeldAsync_IgnoresOtherPeoplesCertifications()
    {
        await using var db = NewContext();
        var a = await AddStaffAsync(db, "Personal Trainer");
        var other = await AddStaffAsync(db, "Personal Trainer");
        await AddCertificationAsync(db, other.UserId, "CPR");

        var held = await StaffScheduleService.LoadHeldAsync(db, new[] { a.UserId });

        Assert.AreEqual(0, held[a.UserId].Count);
    }

    [TestMethod]
    public async Task GetRequirementsForRoleAsync_ReturnsThatRolesCertificationsInOrder()
    {
        await using var db = NewContext();
        await AddRequirementAsync(db, "Manager", "Zeta");
        await AddRequirementAsync(db, "Manager", "Alpha");
        await AddRequirementAsync(db, "Front Desk Associate", "CPR");

        var needs = await StaffScheduleService.GetRequirementsForRoleAsync(db, "Manager");

        CollectionAssert.AreEqual(new[] { "Alpha", "Zeta" }, needs);
        Assert.AreEqual(0, (await StaffScheduleService.GetRequirementsForRoleAsync(db, "Nobody")).Count);
    }

    [TestMethod]
    public async Task AddCertificationAsync_NewCertification_IsStoredWithDatesTruncatedAndAudited()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db, "Terry");

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, worker.UserId, "  CPR  ",
            new DateTime(2030, 1, 5, 14, 0, 0), new DateTime(2032, 1, 5, 9, 30, 0));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("CPR recorded for Terry.", result.Message);
        await using var check = NewContext();
        var cert = await check.StaffCertifications.SingleAsync();
        Assert.AreEqual(worker.UserId, cert.StaffId);
        Assert.AreEqual("CPR", cert.Name);
        Assert.AreEqual(new DateTime(2030, 1, 5), cert.IssuedOn);
        Assert.AreEqual(new DateTime(2032, 1, 5), cert.ExpiresOn);
        Assert.AreEqual(1, await AuditCountAsync(check, "CertificationRecorded"));
    }

    [TestMethod]
    public async Task AddCertificationAsync_WithoutDates_StoresNulls()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db);

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, worker.UserId, "AED", null, null);

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        var cert = await check.StaffCertifications.SingleAsync();
        Assert.IsNull(cert.IssuedOn);
        Assert.IsNull(cert.ExpiresOn);
    }

    [TestMethod]
    public async Task AddCertificationAsync_SameNameAgain_UpdatesTheExistingRow()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db);
        await AddCertificationAsync(db, worker.UserId, "CPR", new DateTime(2025, 1, 1));

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, worker.UserId, "CPR", null, new DateTime(2035, 1, 1));

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        var cert = await check.StaffCertifications.SingleAsync();
        Assert.AreEqual(new DateTime(2035, 1, 1), cert.ExpiresOn);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("a")]
    [DataRow("   ")]
    public async Task AddCertificationAsync_NameTooShort_IsRejected(string name)
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db);

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, worker.UserId, name, null, null);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "certification name");
    }

    [TestMethod]
    public async Task AddCertificationAsync_NameTooLong_IsRejected()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db);

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, worker.UserId, new string('x', 101), null, null);

        Assert.IsFalse(result.Success);
    }

    [TestMethod]
    public async Task AddCertificationAsync_ExpiryBeforeIssue_IsRejected()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db);

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, worker.UserId, "CPR",
            new DateTime(2030, 1, 5), new DateTime(2030, 1, 4));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "expire before");
    }

    [TestMethod]
    public async Task AddCertificationAsync_ExpiryOnTheIssueDay_IsAllowed()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db);

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, worker.UserId, "CPR",
            new DateTime(2030, 1, 5), new DateTime(2030, 1, 5));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task AddCertificationAsync_UnknownStaff_IsRejected()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await StaffScheduleService.AddCertificationAsync(db, manager.UserId, 99999, "CPR", null, null);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Choose a staff member");
    }

    [TestMethod]
    public async Task RemoveCertificationAsync_Removes_AndReportsMissing()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddTrainerAsync(db);
        var cert = await AddCertificationAsync(db, worker.UserId, "CPR");

        var removed = await StaffScheduleService.RemoveCertificationAsync(db, manager.UserId, cert.CertificationId);
        var again = await StaffScheduleService.RemoveCertificationAsync(db, manager.UserId, cert.CertificationId);

        Assert.IsTrue(removed.Success);
        Assert.AreEqual("Certification removed.", removed.Message);
        Assert.IsFalse(again.Success);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.StaffCertifications.CountAsync());
        Assert.AreEqual(1, await AuditCountAsync(check, "CertificationRemoved"));
    }

    [TestMethod]
    public async Task AddRequirementAsync_StoresTrimmedRequirement_AndRejectsDuplicates()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var first = await StaffScheduleService.AddRequirementAsync(db, manager.UserId, " Lifeguard ", " CPR ");
        var duplicate = await StaffScheduleService.AddRequirementAsync(db, manager.UserId, "Lifeguard", "CPR");

        Assert.IsTrue(first.Success);
        Assert.AreEqual("Lifeguard now requires CPR.", first.Message);
        Assert.IsFalse(duplicate.Success);
        StringAssert.Contains(duplicate.Message, "already requires");
        await using var check = NewContext();
        var stored = await check.RoleRequirements.SingleAsync();
        Assert.AreEqual("Lifeguard", stored.Role);
        Assert.AreEqual("CPR", stored.Certification);
        Assert.AreEqual(1, await AuditCountAsync(check, "RoleRequirementAdded"));
    }

    [TestMethod]
    [DataRow("a", "CPR")]
    [DataRow("Manager", "x")]
    [DataRow("", "CPR")]
    public async Task AddRequirementAsync_ShortValues_AreRejected(string role, string certification)
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await StaffScheduleService.AddRequirementAsync(db, manager.UserId, role, certification);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "2–100");
    }

    [TestMethod]
    public async Task AddRequirementAsync_LongValues_AreRejected()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var longRole = await StaffScheduleService.AddRequirementAsync(db, manager.UserId, new string('r', 51), "CPR");
        var longCert = await StaffScheduleService.AddRequirementAsync(db, manager.UserId, "Manager", new string('c', 101));

        Assert.IsFalse(longRole.Success);
        Assert.IsFalse(longCert.Success);
    }

    [TestMethod]
    public async Task RemoveRequirementAsync_Removes_AndReportsMissing()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var requirement = await AddRequirementAsync(db, "Manager", "Leadership");

        var removed = await StaffScheduleService.RemoveRequirementAsync(db, manager.UserId, requirement.RequirementId);
        var again = await StaffScheduleService.RemoveRequirementAsync(db, manager.UserId, requirement.RequirementId);

        Assert.IsTrue(removed.Success);
        Assert.IsFalse(again.Success);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.RoleRequirements.CountAsync());
        Assert.AreEqual(1, await AuditCountAsync(check, "RoleRequirementRemoved"));
    }

    // ---- Checking and saving a shift --------------------------------------------------------------------

    [TestMethod]
    public async Task PreviewAsync_ValidShift_HasNoConflictsAndNoWarnings()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9)));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("No conflicts.", result.Message);
        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_BadRoleZoneAndNotes_ReportsEachProblem()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        var input = new ShiftInput(null, worker.UserId, "x", new string('z', 101), Future(3, 9), Future(3, 13), new string('n', 201));

        var result = await StaffScheduleService.PreviewAsync(db, input);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Choose a role");
        StringAssert.Contains(result.Message, "location or zone");
        StringAssert.Contains(result.Message, "Notes can be at most 200");
    }

    [TestMethod]
    public async Task PreviewAsync_NullRoleZoneAndNotes_AreTreatedAsEmpty()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        var input = new ShiftInput(null, worker.UserId, null!, null!, Future(3, 9), Future(3, 13), null);

        var result = await StaffScheduleService.PreviewAsync(db, input);

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "Choose a role");
    }

    [TestMethod]
    public async Task PreviewAsync_EndNotAfterStart_StopsEarlyWithThatError()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        var input = new ShiftInput(null, worker.UserId, worker.Role, "Lobby", Future(3, 9), Future(3, 9), null);

        var result = await StaffScheduleService.PreviewAsync(db, input);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("The shift must end after it starts.", result.Message);
    }

    [TestMethod]
    public async Task PreviewAsync_ShiftLongerThanSixteenHours_IsRejected_ButSixteenIsFine()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);

        var tooLong = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 1), hours: 17));
        var exactly = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 1), hours: 16));

        Assert.IsFalse(tooLong.Success);
        StringAssert.Contains(tooLong.Message, "longer than 16 hours");
        Assert.IsTrue(exactly.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_ShiftAlreadyOver_IsRejected()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(-3, 9)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "already over");
    }

    [TestMethod]
    public async Task PreviewAsync_UnknownStaff_ReturnsEarlyWithChooseStaff()
    {
        await using var db = NewContext();
        var input = new ShiftInput(null, 99999, "Manager", "Office", Future(3, 9), Future(3, 13), null);

        var result = await StaffScheduleService.PreviewAsync(db, input);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("Choose a staff member.", result.Message);
    }

    [TestMethod]
    [DataRow(StaffStatus.Inactive, "inactive")]
    [DataRow(StaffStatus.OnLeave, "on leave")]
    public async Task PreviewAsync_StaffNotActive_IsRejected(StaffStatus status, string text)
    {
        await using var db = NewContext();
        var worker = await AddStaffAsync(db, "Front Desk Associate", status);

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9)));

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, text);
    }

    [TestMethod]
    public async Task PreviewAsync_InactiveStaffWithBadTimes_ReportsBoth()
    {
        await using var db = NewContext();
        var worker = await AddStaffAsync(db, "Front Desk Associate", StaffStatus.Inactive);
        var input = new ShiftInput(null, worker.UserId, worker.Role, "Lobby", Future(3, 9), Future(3, 8), null);

        var result = await StaffScheduleService.PreviewAsync(db, input);

        StringAssert.Contains(result.Message, "must end after it starts");
        StringAssert.Contains(result.Message, "inactive");
    }

    [TestMethod]
    public async Task PreviewAsync_OverlappingShift_IsAConflict_ForSameDayAndOvernightShifts()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, worker.UserId, Future(3, 9), Future(3, 13));
        await AddShiftAsync(db, worker.UserId, Future(6, 22), Future(7, 4));

        var sameDay = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 12)));
        var overnight = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(7, 2), hours: 2));

        Assert.IsFalse(sameDay.Success);
        StringAssert.Contains(sameDay.Message, "already has a shift that overlaps");
        Assert.IsFalse(overnight.Success);
        StringAssert.Contains(overnight.Message, "already has a shift that overlaps");
    }

    [TestMethod]
    public async Task PreviewAsync_AdjacentShiftAndOtherPeoplesShifts_DoNotConflict()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        var other = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, worker.UserId, Future(3, 9), Future(3, 13));
        await AddShiftAsync(db, other.UserId, Future(3, 13), Future(3, 17));

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 13)));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_EditingAShift_DoesNotConflictWithItself()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        var shift = await AddShiftAsync(db, worker.UserId, Future(3, 9), Future(3, 13));

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 10), scheduleId: shift.ScheduleId));

        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    public async Task PreviewAsync_MissingCertification_IsAWarningNotAnError()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await AddRequirementAsync(db, worker.Role, "CPR");
        await AddRequirementAsync(db, worker.Role, "AED");
        await AddCertificationAsync(db, worker.UserId, "AED");

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9)));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(1, result.Warnings.Count);
        StringAssert.Contains(result.Warnings[0], "missing CPR");
    }

    [TestMethod]
    public async Task PreviewAsync_CertificationExpiredBeforeTheShift_IsAWarning()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await AddRequirementAsync(db, worker.Role, "CPR");
        await AddCertificationAsync(db, worker.UserId, "CPR", Future(2, 0));

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9)));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Warnings.Single(), "expired");
    }

    [TestMethod]
    public async Task PreviewAsync_RequirementsMet_NoWarning()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await AddRequirementAsync(db, worker.Role, "CPR");
        await AddCertificationAsync(db, worker.UserId, "CPR", Future(30, 0));

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9)));

        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_RoleDifferentFromTheStaffRole_IsAWarning_IgnoringCase()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);

        var different = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9), role: "Manager"));
        var sameIgnoringCase = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9), role: "front desk associate"));

        Assert.IsTrue(different.Success);
        StringAssert.Contains(different.Warnings.Single(), "not Manager");
        Assert.AreEqual(0, sameIgnoringCase.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_LongShift_IsAWarningAboveTenHours_OnlyAboveTen()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);

        var twelve = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 6), hours: 12));
        var ten = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(4, 6), hours: 10));

        StringAssert.Contains(twelve.Warnings.Single(), "long shift");
        Assert.AreEqual(0, ten.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_ShiftOutsideOpeningHours_IsAWarning()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await SetFacilityHoursAsync(db, 8, 20);

        var early = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 5), hours: 3));
        var inside = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9), hours: 3));

        Assert.IsTrue(early.Success);
        StringAssert.Contains(early.Warnings.Single(), "outside opening hours");
        Assert.AreEqual(0, inside.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_OvernightShift_IsNotCheckedAgainstOpeningHours()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await SetFacilityHoursAsync(db, 8, 20);

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 22), hours: 6));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(0, result.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_ZoneThatIsAnAmenityWithItsOwnHours_UsesThoseHours()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await SetFacilityHoursAsync(db, 8, 20);
        var pool = await AddAmenityAsync(db, "Pool", usesFacilityHours: false);
        await SetFacilityHoursAsync(db, 10, 12, pool.AmenityId);

        var outside = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 8), hours: 1, zone: "Pool"));
        var inside = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 10), hours: 1, zone: "Pool"));

        StringAssert.Contains(outside.Warnings.Single(), "outside opening hours");
        Assert.AreEqual(0, inside.Warnings.Count);
    }

    [TestMethod]
    public async Task PreviewAsync_ZoneThatIsAnInactiveAmenity_IsAWarning()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        await AddAmenityAsync(db, "Sauna", active: false);

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9), hours: 2, zone: "Sauna"));

        StringAssert.Contains(result.Warnings.Single(), "not in service");
    }

    [TestMethod]
    public async Task PreviewAsync_ShiftOnAClosureDate_IsAWarning()
    {
        await using var db = NewContext();
        var worker = await AddFrontDeskAsync(db);
        db.FacilityClosures.Add(new FacilityClosure { Date = Future(3, 0), Reason = "Holiday" });
        await db.SaveChangesAsync();

        var result = await StaffScheduleService.PreviewAsync(db, ShiftFor(worker, Future(3, 9), hours: 2));

        StringAssert.Contains(result.Warnings.Single(), "Holiday");
    }

    [TestMethod]
    public async Task SaveShiftAsync_NewShift_IsSavedNotifiedAndAudited()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db, "Frankie");

        var result = await StaffScheduleService.SaveShiftAsync(db, manager.UserId,
            ShiftFor(worker, Future(3, 9), zone: "  Lobby  ", notes: "  bring keys  "));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Shift assigned for Frankie.", result.Message);
        await using var check = NewContext();
        var shift = await check.StaffSchedules.SingleAsync();
        Assert.AreEqual(worker.UserId, shift.StaffId);
        Assert.AreEqual("Lobby", shift.LocationZone);
        Assert.AreEqual("bring keys", shift.Notes);
        Assert.AreEqual(Future(3, 9), shift.ShiftStart);
        Assert.AreEqual(Future(3, 13), shift.ShiftEnd);
        var notices = await NotificationsForAsync(check, worker.UserId);
        Assert.AreEqual("New shift assigned", notices.Single().Subject);
        var audit = await check.AuditLogs.SingleAsync(a => a.Action == "ShiftAssigned");
        Assert.AreEqual(AuditSeverity.Info, audit.Severity);
    }

    [TestMethod]
    public async Task SaveShiftAsync_BlankNotes_AreStoredAsNull()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db);

        await StaffScheduleService.SaveShiftAsync(db, manager.UserId, ShiftFor(worker, Future(3, 9), notes: "   "));

        await using var check = NewContext();
        Assert.IsNull((await check.StaffSchedules.SingleAsync()).Notes);
    }

    [TestMethod]
    public async Task SaveShiftAsync_WithWarnings_SavesAndLogsAWarningAudit()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db);

        var result = await StaffScheduleService.SaveShiftAsync(db, manager.UserId, ShiftFor(worker, Future(3, 9), role: "Manager"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(1, result.Warnings.Count);
        await using var check = NewContext();
        var audit = await check.AuditLogs.SingleAsync(a => a.Action == "ShiftAssigned");
        Assert.AreEqual(AuditSeverity.Warning, audit.Severity);
        Assert.IsNotNull(audit.Details);
    }

    [TestMethod]
    public async Task SaveShiftAsync_Conflict_SavesNothing()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, worker.UserId, Future(3, 9), Future(3, 13));

        var result = await StaffScheduleService.SaveShiftAsync(db, manager.UserId, ShiftFor(worker, Future(3, 10)));

        Assert.IsFalse(result.Success);
        await using var check = NewContext();
        Assert.AreEqual(1, await check.StaffSchedules.CountAsync());
        Assert.AreEqual(0, (await NotificationsForAsync(check, worker.UserId)).Count);
    }

    [TestMethod]
    public async Task SaveShiftAsync_UpdateSameStaff_MovesTheShiftAndNotifies()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db);
        var shift = await AddShiftAsync(db, worker.UserId, Future(3, 9), Future(3, 13), worker.Role, "Lobby");

        var result = await StaffScheduleService.SaveShiftAsync(db, manager.UserId,
            ShiftFor(worker, Future(3, 10), hours: 5, zone: "Gym", scheduleId: shift.ScheduleId));

        Assert.IsTrue(result.Success);
        Assert.AreEqual($"Shift updated for {worker.Name}.", result.Message);
        await using var check = NewContext();
        var saved = await check.StaffSchedules.SingleAsync();
        Assert.AreEqual(Future(3, 10), saved.ShiftStart);
        Assert.AreEqual(Future(3, 15), saved.ShiftEnd);
        Assert.AreEqual("Gym", saved.LocationZone);
        Assert.AreEqual("Your shift was changed", (await NotificationsForAsync(check, worker.UserId)).Single().Subject);
        Assert.AreEqual(1, await AuditCountAsync(check, "ShiftUpdated"));
    }

    [TestMethod]
    public async Task SaveShiftAsync_UpdateToADifferentPerson_ReassignsTheShift()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var first = await AddFrontDeskAsync(db);
        var second = await AddFrontDeskAsync(db);
        var shift = await AddShiftAsync(db, first.UserId, Future(3, 9), Future(3, 13));

        var result = await StaffScheduleService.SaveShiftAsync(db, manager.UserId,
            ShiftFor(second, Future(3, 9), scheduleId: shift.ScheduleId));

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        Assert.AreEqual(second.UserId, (await check.StaffSchedules.SingleAsync()).StaffId);
    }

    [TestMethod]
    public async Task SaveShiftAsync_UpdateOfAMissingShift_Fails()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db);

        var result = await StaffScheduleService.SaveShiftAsync(db, manager.UserId, ShiftFor(worker, Future(3, 9), scheduleId: 99999));

        Assert.IsFalse(result.Success);
        Assert.AreEqual("That shift no longer exists.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.StaffSchedules.CountAsync());
    }

    // ---- Deleting ---------------------------------------------------------------------------------------

    [TestMethod]
    public async Task DeleteShiftAsync_FutureShift_IsRemovedAndTheStaffMemberIsTold()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db, "Frankie");
        var shift = await AddShiftAsync(db, worker.UserId, Future(3, 9), Future(3, 13));

        var result = await StaffScheduleService.DeleteShiftAsync(db, manager.UserId, shift.ScheduleId);

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Shift removed for Frankie.", result.Message);
        await using var check = NewContext();
        Assert.AreEqual(0, await check.StaffSchedules.CountAsync());
        Assert.AreEqual("Shift removed", (await NotificationsForAsync(check, worker.UserId)).Single().Subject);
        Assert.AreEqual(1, await AuditCountAsync(check, "ShiftRemoved"));
    }

    [TestMethod]
    public async Task DeleteShiftAsync_ShiftAlreadyOver_IsRemovedWithoutANotification()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var worker = await AddFrontDeskAsync(db);
        var shift = await AddShiftAsync(db, worker.UserId, Future(-3, 9), Future(-3, 13));

        var result = await StaffScheduleService.DeleteShiftAsync(db, manager.UserId, shift.ScheduleId);

        Assert.IsTrue(result.Success);
        await using var check = NewContext();
        Assert.AreEqual(0, (await NotificationsForAsync(check, worker.UserId)).Count);
    }

    [TestMethod]
    public async Task DeleteShiftAsync_StaffRecordGone_UsesAGenericName()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);
        var shift = await AddShiftAsync(db, 99999, Future(3, 9), Future(3, 13));

        var result = await StaffScheduleService.DeleteShiftAsync(db, manager.UserId, shift.ScheduleId);

        Assert.IsTrue(result.Success);
        Assert.AreEqual("Shift removed for staff.", result.Message);
    }

    [TestMethod]
    public async Task DeleteShiftAsync_MissingShift_Fails()
    {
        await using var db = NewContext();
        var manager = await AddManagerAsync(db);

        var result = await StaffScheduleService.DeleteShiftAsync(db, manager.UserId, 99999);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("That shift no longer exists.", result.Message);
    }

    // ---- Reading ----------------------------------------------------------------------------------------

    [TestMethod]
    public async Task GetShiftsAsync_NoShifts_ReturnsEmpty()
    {
        await using var db = NewContext();

        var rows = await StaffScheduleService.GetShiftsAsync(db, Future(0, 0), Future(30, 0));

        Assert.AreEqual(0, rows.Count);
    }

    [TestMethod]
    public async Task GetShiftsAsync_FiltersByWindowAndStaff_AndOrdersByStart()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db, "A");
        var b = await AddFrontDeskAsync(db, "B");
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13));
        await AddShiftAsync(db, b.UserId, Future(4, 9), Future(4, 13));
        await AddShiftAsync(db, a.UserId, Future(20, 9), Future(20, 13));
        await AddShiftAsync(db, a.UserId, Future(3, 20), Future(4, 9));

        var all = await StaffScheduleService.GetShiftsAsync(db, Future(4, 0), Future(6, 0));
        var onlyA = await StaffScheduleService.GetShiftsAsync(db, Future(4, 0), Future(6, 0), a.UserId);

        Assert.AreEqual(3, all.Count);
        Assert.IsTrue(all.Select(r => r.Shift.ShiftStart).SequenceEqual(all.Select(r => r.Shift.ShiftStart).OrderBy(s => s)));
        Assert.AreEqual(2, onlyA.Count);
        Assert.IsTrue(onlyA.All(r => r.StaffName == "A"));
        Assert.AreEqual(a.Role, onlyA[0].StaffRole);
        Assert.AreEqual(StaffStatus.Active, onlyA[0].StaffStatus);
    }

    [TestMethod]
    public async Task GetShiftsAsync_WindowEdgesAreExclusive()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13));

        var endsAtFrom = await StaffScheduleService.GetShiftsAsync(db, Future(5, 13), Future(6, 0));
        var startsAtTo = await StaffScheduleService.GetShiftsAsync(db, Future(4, 0), Future(5, 9));

        Assert.AreEqual(0, endsAtFrom.Count);
        Assert.AreEqual(0, startsAtTo.Count);
    }

    [TestMethod]
    public async Task GetShiftsAsync_OverlappingShiftsOfTheSamePerson_AreFlaggedOnBoth()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13));
        await AddShiftAsync(db, a.UserId, Future(5, 12), Future(5, 16));

        var rows = await StaffScheduleService.GetShiftsAsync(db, Future(5, 0), Future(6, 0));

        Assert.AreEqual(2, rows.Count);
        Assert.IsTrue(rows.All(r => r.Conflicts.Count == 1 && r.Conflicts[0].StartsWith("Overlaps another shift")));
    }

    [TestMethod]
    public async Task GetShiftsAsync_OverlapWithAShiftOutsideTheWindow_IsStillFound()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, a.UserId, Future(5, 22), Future(6, 6));
        await AddShiftAsync(db, a.UserId, Future(6, 5), Future(6, 8));

        var rows = await StaffScheduleService.GetShiftsAsync(db, Future(6, 7), Future(7, 0));

        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual(1, rows[0].Conflicts.Count);
    }

    [TestMethod]
    [DataRow(StaffStatus.Inactive, "inactive")]
    [DataRow(StaffStatus.OnLeave, "on leave")]
    public async Task GetShiftsAsync_StaffNotActive_IsAConflict(StaffStatus status, string text)
    {
        await using var db = NewContext();
        var a = await AddStaffAsync(db, "Front Desk Associate", status);
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13));

        var rows = await StaffScheduleService.GetShiftsAsync(db, Future(5, 0), Future(6, 0));

        StringAssert.Contains(rows.Single().Conflicts.Single(), text);
        Assert.AreEqual(status, rows.Single().StaffStatus);
    }

    [TestMethod]
    public async Task GetShiftsAsync_MissingCertificationAndRoleMismatch_AreWarnings()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db);
        await AddRequirementAsync(db, "Manager", "Leadership");
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13), "manager");

        var rows = await StaffScheduleService.GetShiftsAsync(db, Future(5, 0), Future(6, 0));

        var warnings = rows.Single().Warnings;
        Assert.AreEqual(2, warnings.Count);
        StringAssert.Contains(warnings[0], "Missing certification: Leadership");
        StringAssert.Contains(warnings[1], "Staff role is Front Desk Associate");
    }

    [TestMethod]
    public async Task GetShiftsAsync_MetRequirement_HasNoWarnings()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db);
        await AddRequirementAsync(db, a.Role, "CPR");
        await AddCertificationAsync(db, a.UserId, "CPR");
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13), a.Role);

        var rows = await StaffScheduleService.GetShiftsAsync(db, Future(5, 0), Future(6, 0));

        Assert.AreEqual(0, rows.Single().Warnings.Count);
        Assert.AreEqual(0, rows.Single().Conflicts.Count);
    }

    [TestMethod]
    public async Task GetShiftsAsync_ShiftForAMissingPerson_ShowsUnknownStaff()
    {
        await using var db = NewContext();
        await AddShiftAsync(db, 99999, Future(5, 9), Future(5, 13));

        var rows = await StaffScheduleService.GetShiftsAsync(db, Future(5, 0), Future(6, 0));

        var row = rows.Single();
        Assert.AreEqual("Unknown staff", row.StaffName);
        Assert.AreEqual(string.Empty, row.StaffRole);
        Assert.AreEqual(StaffStatus.Inactive, row.StaffStatus);
        Assert.AreEqual(0, row.Conflicts.Count);
        Assert.AreEqual(0, row.Warnings.Count);
    }

    [TestMethod]
    public async Task ScanAsync_NoProblems_ReturnsNothing()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13), a.Role);
        await AddShiftAsync(db, a.UserId, Future(5, 13), Future(5, 17), a.Role);

        var issues = await StaffScheduleService.ScanAsync(db, Future(5, 0), Future(6, 0));

        Assert.AreEqual(0, issues.Count);
    }

    [TestMethod]
    public async Task ScanAsync_DoubleBooking_IsReportedOncePerPair()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db, "Alex");
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13), a.Role);
        await AddShiftAsync(db, a.UserId, Future(5, 12), Future(5, 16), a.Role);

        var issues = await StaffScheduleService.ScanAsync(db, Future(5, 0), Future(6, 0));

        var issue = issues.Single();
        Assert.IsTrue(issue.IsConflict);
        StringAssert.Contains(issue.Message, "Alex is double-booked");
    }

    [TestMethod]
    public async Task ScanAsync_InactiveStaffAndMissingCertification_AreListedWithTheirSeverity()
    {
        await using var db = NewContext();
        var inactive = await AddStaffAsync(db, "Front Desk Associate", StaffStatus.Inactive, "Ivy");
        var worker = await AddTrainerAsync(db, "Wes");
        await AddRequirementAsync(db, worker.Role, "CPR");
        await AddShiftAsync(db, inactive.UserId, Future(5, 9), Future(5, 13), inactive.Role);
        await AddShiftAsync(db, worker.UserId, Future(5, 9), Future(5, 13), worker.Role);

        var issues = await StaffScheduleService.ScanAsync(db, Future(5, 0), Future(6, 0));

        Assert.AreEqual(2, issues.Count);
        var conflict = issues.Single(i => i.IsConflict);
        StringAssert.Contains(conflict.Message, "Ivy");
        StringAssert.Contains(conflict.Message, "inactive");
        var warning = issues.Single(i => !i.IsConflict);
        StringAssert.Contains(warning.Message, "Wes");
        StringAssert.Contains(warning.Message, "Missing certification: CPR");
    }

    [TestMethod]
    public async Task ScanAsync_RoleMismatchWarning_IsNotListed()
    {
        await using var db = NewContext();
        var a = await AddFrontDeskAsync(db);
        await AddShiftAsync(db, a.UserId, Future(5, 9), Future(5, 13), "Manager");

        var issues = await StaffScheduleService.ScanAsync(db, Future(5, 0), Future(6, 0));

        Assert.AreEqual(0, issues.Count);
    }
}
