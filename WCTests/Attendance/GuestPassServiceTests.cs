using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Attendance;

[TestClass]
public sealed class GuestPassServiceTests : DbTestBase
{
    private readonly AttendanceFakeGateway gateway = new();

    private async Task<GuestDayPass> ReloadPassAsync(int id)
    {
        await using var db = NewContext();
        return await db.GuestDayPasses.AsNoTracking().FirstAsync(p => p.GuestDayPassId == id);
    }

    // ---- Small helpers -------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow(null, "")]
    [DataRow("", "")]
    [DataRow("  gp-abcd-2345  ", "GP-ABCD-2345")]
    [DataRow("GP-ABCD-2345", "GP-ABCD-2345")]
    public void NormalizeCode_TrimsAndUpperCases(string? input, string expected) =>
        Assert.AreEqual(expected, GuestPassService.NormalizeCode(input));

    [TestMethod]
    public void WaiverConstants_AreSet()
    {
        Assert.AreEqual("Guest Day Pass Waiver", GuestPassService.WaiverType);
        Assert.AreEqual("1.0", GuestPassService.WaiverVersion);
        Assert.IsFalse(string.IsNullOrWhiteSpace(GuestPassService.WaiverText));
    }

    [TestMethod]
    public void GuestPassResult_SucceededOnlyWhenIssued()
    {
        Assert.IsTrue(new GuestPassResult(GuestPassOutcome.Issued, "ok").Succeeded);
        foreach (var outcome in new[] { GuestPassOutcome.PaymentDeclined, GuestPassOutcome.NotAllowed, GuestPassOutcome.Invalid, GuestPassOutcome.NotFound })
        {
            Assert.IsFalse(new GuestPassResult(outcome, "no").Succeeded);
        }
    }

    // ---- ExpireStaleAsync ----------------------------------------------------------------------------------

    [TestMethod]
    public async Task ExpireStale_ClosesActiveAndPendingPassesWhoseDateHasPassed()
    {
        await using var db = NewContext();
        var yesterday = DateTime.Today.AddDays(-1);
        var active = await AttendanceTestData.AddPassAsync(db, visitDate: yesterday, status: GuestDayPassStatus.Active);
        var pending = await AttendanceTestData.AddPassAsync(db, visitDate: yesterday, status: GuestDayPassStatus.Pending);
        var cancelled = await AttendanceTestData.AddPassAsync(db, visitDate: yesterday, status: GuestDayPassStatus.Cancelled);
        var expired = await AttendanceTestData.AddPassAsync(db, visitDate: yesterday, status: GuestDayPassStatus.Expired);
        var today = await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today, status: GuestDayPassStatus.Active);
        var future = await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today.AddDays(2), status: GuestDayPassStatus.Pending);

        await GuestPassService.ExpireStaleAsync(db);

        Assert.AreEqual(GuestDayPassStatus.Expired, (await ReloadPassAsync(active.GuestDayPassId)).PassStatus);
        Assert.AreEqual(GuestDayPassStatus.Expired, (await ReloadPassAsync(pending.GuestDayPassId)).PassStatus);
        Assert.AreEqual(GuestDayPassStatus.Cancelled, (await ReloadPassAsync(cancelled.GuestDayPassId)).PassStatus);
        Assert.AreEqual(GuestDayPassStatus.Expired, (await ReloadPassAsync(expired.GuestDayPassId)).PassStatus);
        Assert.AreEqual(GuestDayPassStatus.Active, (await ReloadPassAsync(today.GuestDayPassId)).PassStatus);
        Assert.AreEqual(GuestDayPassStatus.Pending, (await ReloadPassAsync(future.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task ExpireStale_WithNothingStaleDoesNothing()
    {
        await using var db = NewContext();

        await GuestPassService.ExpireStaleAsync(db);

        Assert.AreEqual(0, await db.GuestDayPasses.CountAsync());
    }

    // ---- Lookups -------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task FindByCode_IgnoresCaseAndSurroundingSpaces()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, code: "GP-ABCD-2345");

        var found = await GuestPassService.FindByCodeAsync(db, "  gp-abcd-2345 ");

        Assert.AreEqual(pass.GuestDayPassId, found?.GuestDayPassId);
    }

    [TestMethod]
    public async Task FindByCode_UnknownBlankOrMissingCodeFindsNothing()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, code: "GP-ABCD-2345");

        Assert.IsNull(await GuestPassService.FindByCodeAsync(db, "GP-ZZZZ-9999"));
        Assert.IsNull(await GuestPassService.FindByCodeAsync(db, "   "));
        Assert.IsNull(await GuestPassService.FindByCodeAsync(db, null));
    }

    [TestMethod]
    public async Task GetPassesForAccount_ReturnsOnlyThatAccountsNewestTwentyFirst()
    {
        await using var db = NewContext();
        var owner = await AttendanceTestData.AddMemberAsync(db);
        var other = await AttendanceTestData.AddMemberAsync(db);
        for (var i = 0; i < 22; i++)
        {
            await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today.AddDays(i), memberId: owner.UserId);
        }

        await AttendanceTestData.AddPassAsync(db, memberId: other.UserId);

        var passes = await GuestPassService.GetPassesForAccountAsync(db, owner.UserId);

        Assert.AreEqual(20, passes.Count);
        Assert.IsTrue(passes.All(p => p.MemberId == owner.UserId));
        Assert.AreEqual(DateTime.Today.AddDays(21), passes[0].VisitDate);
        Assert.AreEqual(DateTime.Today.AddDays(2), passes[^1].VisitDate);
    }

    [TestMethod]
    public async Task GetPassesForAccount_SameDayPassesComeNewestIdFirst()
    {
        await using var db = NewContext();
        var owner = await AttendanceTestData.AddMemberAsync(db);
        var first = await AttendanceTestData.AddPassAsync(db, memberId: owner.UserId);
        var second = await AttendanceTestData.AddPassAsync(db, memberId: owner.UserId);

        var passes = await GuestPassService.GetPassesForAccountAsync(db, owner.UserId);

        CollectionAssert.AreEqual(new[] { second.GuestDayPassId, first.GuestDayPassId }, passes.Select(p => p.GuestDayPassId).ToArray());
    }

    [TestMethod]
    public async Task GetTodaysPasses_ListsTodaysUncancelledPassesByGuestName()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, name: "Zed Guest", visitDate: DateTime.Today);
        await AttendanceTestData.AddPassAsync(db, name: "Amy Guest", visitDate: DateTime.Today, status: GuestDayPassStatus.Pending);
        await AttendanceTestData.AddPassAsync(db, name: "Cancelled Guest", visitDate: DateTime.Today, status: GuestDayPassStatus.Cancelled);
        await AttendanceTestData.AddPassAsync(db, name: "Yesterday Guest", visitDate: DateTime.Today.AddDays(-1));
        await AttendanceTestData.AddPassAsync(db, name: "Tomorrow Guest", visitDate: DateTime.Today.AddDays(1));

        var passes = await GuestPassService.GetTodaysPassesAsync(db);

        CollectionAssert.AreEqual(new[] { "Amy Guest", "Zed Guest" }, passes.Select(p => p.GuestName).ToArray());
    }

    // ---- CheckEligibilityAsync -----------------------------------------------------------------------------

    [TestMethod]
    public async Task Eligibility_AValidRequestHasNoProblem()
    {
        await using var db = NewContext();

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request()));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(" a ")]
    public async Task Eligibility_NameTooShort(string name)
    {
        await using var db = NewContext();

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(name: name, signature: "x"));

        Assert.AreEqual("Enter the guest's full name.", problem);
    }

    [TestMethod]
    public async Task Eligibility_NameTooLong()
    {
        await using var db = NewContext();
        var name = new string('a', 101);

        Assert.AreEqual("Enter the guest's full name.", await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(name: name)));
        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(name: new string('a', 100))));
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("not-an-email")]
    public async Task Eligibility_EmailMissingOrInvalid(string email)
    {
        await using var db = NewContext();

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(email: email));

        Assert.AreEqual("Enter a valid email address for the guest.", problem);
    }

    [TestMethod]
    public async Task Eligibility_EmailLongerThan254Characters()
    {
        await using var db = NewContext();
        var email = new string('a', 250) + "@x.co";

        Assert.AreEqual("Enter a valid email address for the guest.", await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(email: email)));
    }

    [TestMethod]
    [DataRow("abc-def")]
    [DataRow("1234567890123456789012")]
    public async Task Eligibility_PhoneMustBeValidAndShort(string phone)
    {
        await using var db = NewContext();

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(phone: phone));

        Assert.AreEqual("Enter a valid phone number or leave it blank.", problem);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("555-555-0100")]
    public async Task Eligibility_PhoneIsOptional(string? phone)
    {
        await using var db = NewContext();

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(phone: phone)));
    }

    [TestMethod]
    public async Task Eligibility_DateOfBirthIsRequiredAndMustBeReal()
    {
        await using var db = NewContext();
        const string message = "Enter the guest's date of birth.";

        Assert.AreEqual(message, await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(defaultDob: false)));
        Assert.AreEqual(message, await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(dateOfBirth: DateTime.MinValue)));
        Assert.AreEqual(message, await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(dateOfBirth: new DateTime(1900, 12, 31))));
        Assert.AreEqual(message, await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(dateOfBirth: DateTime.Today.AddDays(1))));
    }

    [TestMethod]
    public async Task Eligibility_GuestsMustBeOldEnough_ExactlyEighteenIsFine()
    {
        await using var db = NewContext();
        var turnsEighteenToday = DateTime.Today.AddYears(-18);

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(dateOfBirth: turnsEighteenToday)));
        Assert.AreEqual("Guests must be 18 or older.",
            await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(dateOfBirth: turnsEighteenToday.AddDays(1))));
    }

    [TestMethod]
    public async Task Eligibility_MinimumAgeRuleIsConfigurable()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestMinAge, "21");

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(dateOfBirth: DateTime.Today.AddYears(-20)));

        Assert.AreEqual("Guests must be 21 or older.", problem);
    }

    [TestMethod]
    public async Task Eligibility_ZeroMinimumAgeAllowsABabyBornToday()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestMinAge, "0");

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(dateOfBirth: DateTime.Today)));
    }

    [TestMethod]
    public async Task Eligibility_VisitDateCannotBeInThePast()
    {
        await using var db = NewContext();

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(visitDate: DateTime.Today.AddDays(-1)));

        Assert.AreEqual("Choose today or a later visit date.", problem);
    }

    [TestMethod]
    public async Task Eligibility_StopsWhenGuestPassesAreSwitchedOff()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestEnabled, "false");

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request());

        Assert.AreEqual("Guest day passes are not being issued right now.", problem);
    }

    [TestMethod]
    public async Task Eligibility_VisitCannotBeBookedBeyondTheAdvanceLimit()
    {
        await using var db = NewContext();

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(visitDate: DateTime.Today.AddDays(30))));
        Assert.AreEqual("Passes can be booked up to 30 days ahead.",
            await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(visitDate: DateTime.Today.AddDays(31))));
    }

    [TestMethod]
    public async Task Eligibility_ClosedDatesAreRefusedWhileHoursAreEnforced()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddClosureAsync(db, DateTime.Today.AddDays(2), "Staff training");

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(visitDate: DateTime.Today.AddDays(2)));

        StringAssert.Contains(problem, "Staff training");
    }

    [TestMethod]
    public async Task Eligibility_ClosedDatesAreIgnoredWhenHoursAreNotEnforced()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddClosureAsync(db, DateTime.Today.AddDays(2), "Staff training");
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.EnforceHours, "false");

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(visitDate: DateTime.Today.AddDays(2))));
    }

    [TestMethod]
    public async Task Eligibility_NoMorePassesOnADayThatIsFull()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestMaxPerDay, "1");
        await AttendanceTestData.AddPassAsync(db, email: "someone.else@attendance.test", visitDate: DateTime.Today);

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request());

        Assert.AreEqual("No more guest passes are available for that date.", problem);
    }

    [TestMethod]
    public async Task Eligibility_CancelledPassesDoNotCountTowardTheDailyLimit()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestMaxPerDay, "1");
        await AttendanceTestData.AddPassAsync(db, email: "someone.else@attendance.test", visitDate: DateTime.Today, status: GuestDayPassStatus.Cancelled);

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request()));
    }

    [TestMethod]
    public async Task Eligibility_OneEmailCannotExceedTheMonthlyLimit()
    {
        await using var db = NewContext();
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestMaxPerEmailPerMonth, "1");
        await AttendanceTestData.AddPassAsync(db, email: "SAM.GUEST@attendance.test", visitDate: DateTime.Today, status: GuestDayPassStatus.Expired);

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request());

        Assert.AreEqual("This email has reached the limit of 1 guest visits for the month.", problem);
    }

    [TestMethod]
    public async Task Eligibility_AnActiveMembersEmailIsSentToTheirOwnCredentials()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, email: "Sam.Guest@attendance.test");

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request());

        StringAssert.Contains(problem, "active member");
    }

    [TestMethod]
    public async Task Eligibility_AnInactiveMembersEmailCanStillGetAGuestPass()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddMemberAsync(db, email: "sam.guest@attendance.test", status: MemberMembershipStatus.Inactive);

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request()));
    }

    [TestMethod]
    [DataRow(GuestDayPassStatus.Active, true)]
    [DataRow(GuestDayPassStatus.Pending, true)]
    [DataRow(GuestDayPassStatus.Cancelled, false)]
    [DataRow(GuestDayPassStatus.Expired, false)]
    public async Task Eligibility_ADuplicatePassForTheSameDateIsRefusedOnlyWhileItIsLive(GuestDayPassStatus existing, bool refused)
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, email: "sam.guest@attendance.test", visitDate: DateTime.Today.AddDays(1), status: existing);

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(visitDate: DateTime.Today.AddDays(1)));

        Assert.AreEqual(refused ? "This guest already has a pass for that date." : null, problem);
    }

    [TestMethod]
    public async Task Eligibility_AGuestMayHavePassesOnDifferentDates()
    {
        await using var db = NewContext();
        await AttendanceTestData.AddPassAsync(db, email: "sam.guest@attendance.test", visitDate: DateTime.Today.AddDays(1));

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(visitDate: DateTime.Today.AddDays(2))));
    }

    [TestMethod]
    public async Task Eligibility_TheWaiverMustBeAccepted()
    {
        await using var db = NewContext();

        var problem = await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(waiver: false));

        Assert.AreEqual("The guest must accept the waiver.", problem);
    }

    [TestMethod]
    public async Task Eligibility_TheSignatureMustMatchTheNameIgnoringCaseAndSpaces()
    {
        await using var db = NewContext();

        Assert.IsNull(await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(name: "Sam Guest", signature: "  sam guest ")));
        Assert.AreEqual("Type the guest's full name exactly as entered above to sign the waiver.",
            await GuestPassService.CheckEligibilityAsync(db, AttendanceTestData.Request(name: "Sam Guest", signature: "Samuel Guest")));
    }

    // ---- RegisterAndPayAsync -------------------------------------------------------------------------------

    [TestMethod]
    public async Task Register_ForAnAccountThatDoesNotExist_IsNotAllowed()
    {
        await using var db = NewContext();

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, 9999, null, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.NotAllowed, result.Outcome);
        Assert.IsNull(result.Pass);
        Assert.AreEqual(0, gateway.Tokenized.Count);
    }

    [TestMethod]
    public async Task Register_ByStaffWhoCannotCheckPeopleIn_IsNotAllowed()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var instructor = await AttendanceTestData.AddInstructorAsync(db);

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, instructor.UserId, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.NotAllowed, result.Outcome);
        Assert.AreEqual(0, await db.GuestDayPasses.CountAsync());
    }

    [TestMethod]
    public async Task Register_AnInvalidRequestSavesNothingAndChargesNothing()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(waiver: false), AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Invalid, result.Outcome);
        Assert.AreEqual("The guest must accept the waiver.", result.Message);
        Assert.AreEqual(0, await db.GuestDayPasses.CountAsync());
        Assert.AreEqual(0, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task Register_ExpiresStalePassesBeforeCheckingTheLimits()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var stale = await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today.AddDays(-3), status: GuestDayPassStatus.Pending);

        await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestDayPassStatus.Expired, (await ReloadPassAsync(stale.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task Register_WhenAFeeApplies_ACardIsRequired()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), null);

        Assert.AreEqual(GuestPassOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Enter the payment card.", result.Message);
        Assert.AreEqual(0, await db.GuestDayPasses.CountAsync());
    }

    [TestMethod]
    public async Task Register_ACardThatCannotBeReadSavesNoPass()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        gateway.TokenizeResponse = new(false, null, null, null, "Card number is invalid.");

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Card number is invalid.", result.Message);
        Assert.AreEqual(0, await db.GuestDayPasses.CountAsync());
        Assert.AreEqual(0, gateway.Charges.Count);
    }

    [TestMethod]
    public async Task Register_ACardErrorWithoutTextUsesAGenericMessage()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        gateway.TokenizeResponse = new(false, null, null, null, null);

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual("The card could not be read.", result.Message);
    }

    [TestMethod]
    public async Task Register_ApprovedPayment_IssuesAnActivePassAndRecordsTheCharge()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var request = AttendanceTestData.Request(name: "  Sam Guest ", email: " sam.guest@attendance.test ", phone: "555-555-0100",
            dateOfBirth: new DateTime(1985, 6, 7, 13, 30, 0), visitDate: DateTime.Today.AddDays(2).AddHours(9), signature: "sam guest");

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, request, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Issued, result.Outcome);
        Assert.IsTrue(result.Succeeded);
        Assert.IsNotNull(result.Pass);
        StringAssert.StartsWith(result.Message, "Payment approved");

        var pass = await ReloadPassAsync(result.Pass.GuestDayPassId);
        Assert.AreEqual("Sam Guest", pass.GuestName);
        Assert.AreEqual("sam.guest@attendance.test", pass.Email);
        Assert.AreEqual("555-555-0100", pass.Phone);
        Assert.AreEqual(new DateTime(1985, 6, 7), pass.DateOfBirth);
        Assert.AreEqual(DateTime.Today.AddDays(2), pass.VisitDate);
        Assert.AreEqual(member.UserId, pass.MemberId);
        Assert.AreEqual(10m, pass.Amount);
        Assert.AreEqual(GuestDayPassStatus.Active, pass.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Paid, pass.PaymentStatus);
        Assert.IsTrue(pass.WaiverSigned);
        Assert.AreEqual(GuestPassService.WaiverType, pass.WaiverDocumentType);
        Assert.AreEqual(GuestPassService.WaiverVersion, pass.WaiverVersion);
        Assert.AreEqual("Typed-name acknowledgment: sam guest", pass.DigitalSignatureToken);

        var charge = gateway.Charges.Single();
        Assert.AreEqual("tok_visa_4242_ok", charge.Token);
        Assert.AreEqual(10m, charge.Amount);
        StringAssert.Contains(charge.Description, "Sam Guest");

        var record = await db.BillingRecords.AsNoTracking().SingleAsync();
        Assert.AreEqual(pass.GuestDayPassId, record.GuestDayPassId);
        Assert.AreEqual(member.UserId, record.MemberId);
        Assert.AreEqual(BillingChargeType.GuestPass, record.ChargeType);
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
    }

    [TestMethod]
    public async Task Register_BlankPhoneIsStoredAsNull()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(phone: "   "), AttendanceTestData.GoodCard());

        Assert.IsNull((await ReloadPassAsync(result.Pass!.GuestDayPassId)).Phone);
    }

    [TestMethod]
    public async Task Register_UsesTheConfiguredPrice()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestPrice, "25.50");

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual(25.50m, result.Pass!.Amount);
        Assert.AreEqual(25.50m, gateway.Charges.Single().Amount);
    }

    [TestMethod]
    public async Task Register_DeclinedPayment_KeepsAnUnpaidPendingPass()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        gateway.ChargeResponse = new(false, null, "Insufficient funds");

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.PaymentDeclined, result.Outcome);
        Assert.IsFalse(result.Succeeded);
        StringAssert.Contains(result.Message, "Insufficient funds");
        var pass = await ReloadPassAsync(result.Pass!.GuestDayPassId);
        Assert.AreEqual(GuestDayPassStatus.Pending, pass.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Pending, pass.PaymentStatus);
        var record = await db.BillingRecords.AsNoTracking().SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Failed, record.PaymentStatus);
    }

    [TestMethod]
    public async Task Register_FreePass_NeedsNoCardAndIsActiveImmediately()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        await AttendanceTestData.SetRuleAsync(db, SettingCatalog.GuestPrice, "0");

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), null);

        Assert.AreEqual(GuestPassOutcome.Issued, result.Outcome);
        Assert.AreEqual("The pass is ready. There is no fee.", result.Message);
        var pass = await ReloadPassAsync(result.Pass!.GuestDayPassId);
        Assert.AreEqual(GuestDayPassStatus.Active, pass.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Paid, pass.PaymentStatus);
        Assert.AreEqual(0m, pass.Amount);
        Assert.AreEqual(0, gateway.Tokenized.Count);
        Assert.AreEqual(0, await db.BillingRecords.CountAsync());
    }

    [TestMethod]
    public async Task Register_ByFrontDeskStaff_RecordsWhoTookThePayment()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);

        var result = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, desk.UserId, AttendanceTestData.Request(), AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Issued, result.Outcome);
        var record = await db.BillingRecords.AsNoTracking().SingleAsync();
        Assert.AreEqual(desk.UserId, record.RecordedByStaffId);
    }

    // ---- PayAsync ------------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Pay_ForAnAccountThatDoesNotExist_IsNotAllowed()
    {
        await using var db = NewContext();

        var result = await GuestPassService.PayAsync(db, gateway, 9999, null, 1, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Pay_ByStaffWhoCannotCheckPeopleIn_IsNotAllowed()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var trainer = await AttendanceTestData.AddStaffAsync(db, "Personal Trainer");
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: member.UserId, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);

        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, trainer.UserId, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.NotAllowed, result.Outcome);
    }

    [TestMethod]
    public async Task Pay_UnknownPass_IsNotFound()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);

        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, null, 9999, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.NotFound, result.Outcome);
    }

    [TestMethod]
    public async Task Pay_SomeoneElsesPass_IsNotFoundForAMemberButPayableByStaff()
    {
        await using var db = NewContext();
        var owner = await AttendanceTestData.AddMemberAsync(db);
        var other = await AttendanceTestData.AddMemberAsync(db);
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: owner.UserId, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);

        var asMember = await GuestPassService.PayAsync(db, gateway, other.UserId, null, pass.GuestDayPassId, AttendanceTestData.GoodCard());
        var asStaff = await GuestPassService.PayAsync(db, gateway, other.UserId, desk.UserId, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.NotFound, asMember.Outcome);
        Assert.AreEqual(GuestPassOutcome.Issued, asStaff.Outcome);
        var record = await db.BillingRecords.AsNoTracking().SingleAsync();
        Assert.AreEqual(owner.UserId, record.MemberId);
        Assert.AreEqual(desk.UserId, record.RecordedByStaffId);
    }

    [TestMethod]
    [DataRow(GuestDayPassStatus.Active, BillingPaymentStatus.Pending)]
    [DataRow(GuestDayPassStatus.Cancelled, BillingPaymentStatus.Pending)]
    [DataRow(GuestDayPassStatus.Expired, BillingPaymentStatus.Pending)]
    [DataRow(GuestDayPassStatus.Pending, BillingPaymentStatus.Paid)]
    public async Task Pay_APassThatDoesNotNeedPaymentIsRefused(GuestDayPassStatus status, BillingPaymentStatus payment)
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: member.UserId, status: status, payment: payment);

        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, null, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Invalid, result.Outcome);
        Assert.AreEqual("That pass doesn't need a payment.", result.Message);
        Assert.AreEqual(0, gateway.Tokenized.Count);
    }

    [TestMethod]
    public async Task Pay_AfterTheVisitDate_ExpiresThePass()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: member.UserId, visitDate: DateTime.Today.AddDays(-1),
            status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);

        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, null, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Invalid, result.Outcome);
        Assert.AreEqual("The visit date has passed.", result.Message);
        Assert.AreEqual(GuestDayPassStatus.Expired, (await ReloadPassAsync(pass.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task Pay_ACardThatCannotBeReadLeavesThePassPending()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: member.UserId, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        gateway.TokenizeResponse = new(false, null, null, null, "Card expired.");

        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, null, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Invalid, result.Outcome);
        Assert.AreEqual("Card expired.", result.Message);
        Assert.AreEqual(GuestDayPassStatus.Pending, (await ReloadPassAsync(pass.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task Pay_FirstPaymentForAPassActivatesIt()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: member.UserId, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending, amount: 12m);

        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, null, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Issued, result.Outcome);
        var reloaded = await ReloadPassAsync(pass.GuestDayPassId);
        Assert.AreEqual(GuestDayPassStatus.Active, reloaded.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Paid, reloaded.PaymentStatus);
        Assert.AreEqual(12m, gateway.Charges.Single().Amount);
    }

    [TestMethod]
    public async Task Pay_AfterADeclinedRegistration_ReusesTheFailedChargeInsteadOfAddingAnother()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        gateway.ChargeResponse = new(false, null, "Declined");
        var registered = await GuestPassService.RegisterAndPayAsync(db, gateway, member.UserId, null, AttendanceTestData.Request(), AttendanceTestData.GoodCard());
        Assert.AreEqual(GuestPassOutcome.PaymentDeclined, registered.Outcome);

        gateway.ChargeResponse = new(true, "ch_second", null);
        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, null, registered.Pass!.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Issued, result.Outcome);
        var record = await db.BillingRecords.AsNoTracking().SingleAsync();
        Assert.AreEqual(BillingPaymentStatus.Paid, record.PaymentStatus);
        Assert.AreEqual(GuestDayPassStatus.Active, (await ReloadPassAsync(registered.Pass.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task Pay_DeclinedAgain_ReportsTheDeclineAndKeepsThePassPending()
    {
        await using var db = NewContext();
        var member = await AttendanceTestData.AddMemberAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: member.UserId, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);
        gateway.ChargeResponse = new(false, null, "Card declined");

        var result = await GuestPassService.PayAsync(db, gateway, member.UserId, null, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.PaymentDeclined, result.Outcome);
        StringAssert.Contains(result.Message, "Card declined");
        Assert.AreEqual(GuestDayPassStatus.Pending, (await ReloadPassAsync(pass.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task Pay_ForAPassWithoutAnOwner_ChargesTheAccountThatIsPaying()
    {
        await using var db = NewContext();
        var payer = await AttendanceTestData.AddMemberAsync(db);
        var desk = await AttendanceTestData.AddFrontDeskAsync(db);
        var pass = await AttendanceTestData.AddPassAsync(db, memberId: null, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);

        var result = await GuestPassService.PayAsync(db, gateway, payer.UserId, desk.UserId, pass.GuestDayPassId, AttendanceTestData.GoodCard());

        Assert.AreEqual(GuestPassOutcome.Issued, result.Outcome);
        Assert.AreEqual(payer.UserId, (await db.BillingRecords.AsNoTracking().SingleAsync()).MemberId);
    }

    // ---- MarkPaidAsync and CancelAsync ---------------------------------------------------------------------

    [TestMethod]
    public async Task MarkPaid_UnknownPass_DoesNothing()
    {
        await using var db = NewContext();

        await GuestPassService.MarkPaidAsync(db, 9999);
        await db.SaveChangesAsync();

        Assert.AreEqual(0, await db.GuestDayPasses.CountAsync());
    }

    [TestMethod]
    public async Task MarkPaid_ActivatesASignedPendingPassWhoseDateHasNotPassed()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);

        await GuestPassService.MarkPaidAsync(db, pass.GuestDayPassId);
        await db.SaveChangesAsync();

        var reloaded = await ReloadPassAsync(pass.GuestDayPassId);
        Assert.AreEqual(GuestDayPassStatus.Active, reloaded.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Paid, reloaded.PaymentStatus);
    }

    [TestMethod]
    public async Task MarkPaid_RecordsTheGivenPaymentStatus()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);

        await GuestPassService.MarkPaidAsync(db, pass.GuestDayPassId, BillingPaymentStatus.Waived);
        await db.SaveChangesAsync();

        var reloaded = await ReloadPassAsync(pass.GuestDayPassId);
        Assert.AreEqual(BillingPaymentStatus.Waived, reloaded.PaymentStatus);
        Assert.AreEqual(GuestDayPassStatus.Active, reloaded.PassStatus);
    }

    [TestMethod]
    public async Task MarkPaid_WithoutASignedWaiverTheStatusIsRecordedButThePassStaysPending()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending, waiverSigned: false);

        await GuestPassService.MarkPaidAsync(db, pass.GuestDayPassId);
        await db.SaveChangesAsync();

        var reloaded = await ReloadPassAsync(pass.GuestDayPassId);
        Assert.AreEqual(GuestDayPassStatus.Pending, reloaded.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Paid, reloaded.PaymentStatus);
    }

    [TestMethod]
    public async Task MarkPaid_AfterTheVisitDateThePassStaysPending()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, visitDate: DateTime.Today.AddDays(-1), status: GuestDayPassStatus.Pending, payment: BillingPaymentStatus.Pending);

        await GuestPassService.MarkPaidAsync(db, pass.GuestDayPassId);
        await db.SaveChangesAsync();

        Assert.AreEqual(GuestDayPassStatus.Pending, (await ReloadPassAsync(pass.GuestDayPassId)).PassStatus);
    }

    [TestMethod]
    public async Task MarkPaid_NeverReviveACancelledPass()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, status: GuestDayPassStatus.Cancelled, payment: BillingPaymentStatus.Refunded);

        await GuestPassService.MarkPaidAsync(db, pass.GuestDayPassId);
        await db.SaveChangesAsync();

        var reloaded = await ReloadPassAsync(pass.GuestDayPassId);
        Assert.AreEqual(GuestDayPassStatus.Cancelled, reloaded.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Refunded, reloaded.PaymentStatus);
    }

    [TestMethod]
    public async Task Cancel_UnknownPass_DoesNothing()
    {
        await using var db = NewContext();

        await GuestPassService.CancelAsync(db, 9999, BillingPaymentStatus.Refunded);
        await db.SaveChangesAsync();

        Assert.AreEqual(0, await db.GuestDayPasses.CountAsync());
    }

    [TestMethod]
    public async Task Cancel_MarksThePassCancelledWithTheGivenPaymentStatus()
    {
        await using var db = NewContext();
        var pass = await AttendanceTestData.AddPassAsync(db, status: GuestDayPassStatus.Active, payment: BillingPaymentStatus.Paid);

        await GuestPassService.CancelAsync(db, pass.GuestDayPassId, BillingPaymentStatus.Refunded);
        await db.SaveChangesAsync();

        var reloaded = await ReloadPassAsync(pass.GuestDayPassId);
        Assert.AreEqual(GuestDayPassStatus.Cancelled, reloaded.PassStatus);
        Assert.AreEqual(BillingPaymentStatus.Refunded, reloaded.PaymentStatus);
    }
}
