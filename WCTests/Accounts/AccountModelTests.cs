using System.ComponentModel.DataAnnotations;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;

namespace WCTests.Accounts;

[TestClass]
public sealed class AccountModelTests
{
    // ---- User ----------------------------------------------------------------------------------------------

    [TestMethod]
    public void User_NewUser_DefaultsToMemberTypeAndRecentCreationTime()
    {
        var user = new User();

        Assert.AreEqual("Member", user.UserType);
        Assert.IsTrue(DateTime.UtcNow - user.CreatedAt < TimeSpan.FromMinutes(1));
    }

    [TestMethod]
    public void User_CreateAccount_SetsTheProfileAndRestampsCreation()
    {
        var user = new User { CreatedAt = new DateTime(2000, 1, 1) };

        user.CreateAccount("Pat Lee", "pat@x.test", "5555550101", "CARD-1");

        Assert.AreEqual("Pat Lee", user.Name);
        Assert.AreEqual("pat@x.test", user.Email);
        Assert.AreEqual("5555550101", user.Phone);
        Assert.AreEqual("CARD-1", user.AccessCardId);
        Assert.IsTrue(DateTime.UtcNow - user.CreatedAt < TimeSpan.FromMinutes(1));
    }

    [TestMethod]
    public void User_CreateAccount_PhoneAndCardAreOptional()
    {
        var user = new User();

        user.CreateAccount("Pat Lee", "pat@x.test");

        Assert.IsNull(user.Phone);
        Assert.IsNull(user.AccessCardId);
    }

    [TestMethod]
    public void User_UpdateProfile_ReplacesProfileButKeepsCreationTime()
    {
        var created = new DateTime(2020, 5, 5, 0, 0, 0, DateTimeKind.Utc);
        var user = new User { Name = "Old", Email = "old@x.test", Phone = "1", AccessCardId = "A", CreatedAt = created };

        user.UpdateProfile("New Name", "new@x.test");

        Assert.AreEqual("New Name", user.Name);
        Assert.AreEqual("new@x.test", user.Email);
        Assert.IsNull(user.Phone);
        Assert.IsNull(user.AccessCardId);
        Assert.AreEqual(created, user.CreatedAt);
    }

    [TestMethod]
    public void User_CheckIn_RecordsAGrantedEntryForThePerson()
    {
        var user = new User { UserId = 42 };

        var entry = user.CheckIn(CredentialType.Card, "Card ••1234", staffId: 9, station: "Side door");

        Assert.IsTrue(entry.Granted);
        Assert.AreEqual(42, entry.UserId);
        Assert.AreEqual(CredentialType.Card, entry.Credential);
        Assert.AreEqual("Card ••1234", entry.CredentialHint);
        Assert.AreEqual(9, entry.StaffId);
        Assert.AreEqual("Side door", entry.Station);
        Assert.IsNull(entry.DenialReason);
        Assert.IsTrue(DateTime.UtcNow - entry.Timestamp < TimeSpan.FromMinutes(1));
    }

    [TestMethod]
    public void User_CheckIn_DefaultsToMainEntranceWithoutStaffOrHint()
    {
        var entry = new User { UserId = 1 }.CheckIn(CredentialType.KeyFob);

        Assert.AreEqual("Main entrance", entry.Station);
        Assert.IsNull(entry.StaffId);
        Assert.IsNull(entry.CredentialHint);
    }

    [TestMethod]
    public void User_CheckIn_NoteIsKeptAsTheReasonAndCutAtThreeHundredCharacters()
    {
        var user = new User { UserId = 1 };

        Assert.AreEqual("Outside public hours", user.CheckIn(CredentialType.StaffAssisted, note: "Outside public hours").DenialReason);
        Assert.AreEqual(new string('n', 300), user.CheckIn(CredentialType.StaffAssisted, note: new string('n', 500)).DenialReason);
        Assert.AreEqual(new string('n', 300), user.CheckIn(CredentialType.StaffAssisted, note: new string('n', 300)).DenialReason);
    }

    [TestMethod]
    public void User_DeactivateAccount_OnABaseUserDoesNothing()
    {
        var user = new User { UserType = "User" };

        user.DeactivateAccount();

        Assert.AreEqual("User", user.UserType);
    }

    [TestMethod]
    public void User_DeactivateAccount_EachKindOfAccountSwitchesItselfOff()
    {
        var member = new Member();
        var staff = new Staff { Role = "Manager" };
        var household = new HouseholdAccount();

        foreach (User user in new User[] { member, staff, household })
        {
            user.DeactivateAccount();
        }

        Assert.AreEqual(MemberMembershipStatus.Inactive, member.MembershipStatus);
        Assert.AreEqual(StaffStatus.Inactive, staff.Status);
        Assert.AreEqual(HouseholdAccountStatus.Inactive, household.AccountStatus);
    }

    // ---- Member --------------------------------------------------------------------------------------------

    [TestMethod]
    public void Member_NewMember_StartsActive()
    {
        Assert.AreEqual(MemberMembershipStatus.Active, new Member().MembershipStatus);
    }

    [TestMethod]
    public void Member_RequestCancellation_WithoutALoadedPlanHasNoPrice()
    {
        var member = new Member { UserId = 5, MembershipPlanId = 3 };

        var request = member.RequestCancellation();

        Assert.AreEqual(5, request.MemberId);
        Assert.AreEqual(MembershipRequestType.Cancellation, request.Type);
        Assert.AreEqual(3, request.FromPlanId);
        Assert.AreEqual(0m, request.MonthlyPriceBefore);
        Assert.AreEqual(MembershipRequestStatus.Pending, request.Status);
    }

    [TestMethod]
    [DataRow(PlanBillingFrequency.Monthly, 60.0)]
    [DataRow(PlanBillingFrequency.Quarterly, 20.0)]
    [DataRow(PlanBillingFrequency.Annually, 5.0)]
    public void Member_RequestCancellation_RecordsTheMonthlyEquivalentOfTheLoadedPlan(PlanBillingFrequency frequency, double expected)
    {
        var plan = new MembershipPlan { PlanId = 3, PlanName = "Gold", Price = 60m, BillingFrequency = frequency };
        var member = new Member { UserId = 5, MembershipPlanId = 3, MembershipPlan = plan };

        Assert.AreEqual((decimal)expected, member.RequestCancellation().MonthlyPriceBefore);
    }

    // ---- Staff ---------------------------------------------------------------------------------------------

    [TestMethod]
    [DataRow("Personal Trainer", true)]
    [DataRow("Strength TRAINER", true)]
    [DataRow("Fitness Instructor", false)]
    [DataRow("Manager", false)]
    public void Staff_IsTrainer_MatchesTheWordTrainerInTheRole(string role, bool expected)
    {
        Assert.AreEqual(expected, new Staff { Role = role }.IsTrainer);
    }

    [TestMethod]
    public void Staff_UpdateRoleAndCertification_ChangeTheFields()
    {
        var staff = new Staff { Role = "Front Desk Associate" };

        staff.UpdateRole("Manager");
        staff.UpdateCertification("CPR");

        Assert.AreEqual("Manager", staff.Role);
        Assert.AreEqual("CPR", staff.Certification);

        staff.UpdateCertification(null);
        Assert.IsNull(staff.Certification);
    }

    [TestMethod]
    public void Staff_NewStaff_StartsActiveAndDeactivateStaffMakesThemInactive()
    {
        var staff = new Staff { Role = "Manager" };
        Assert.AreEqual(StaffStatus.Active, staff.Status);

        staff.DeactivateStaff();

        Assert.AreEqual(StaffStatus.Inactive, staff.Status);
    }

    // ---- HouseholdAccount ----------------------------------------------------------------------------------

    [TestMethod]
    public void HouseholdAccount_UpdateGuardian_ChangesThePrimaryGuardian()
    {
        var account = new HouseholdAccount { PrimaryGuardianId = 1 };

        account.UpdateGuardian(8);

        Assert.AreEqual(8, account.PrimaryGuardianId);
    }

    [TestMethod]
    public void HouseholdAccount_DeactivateHousehold_MakesTheAccountInactive()
    {
        var account = new HouseholdAccount();
        Assert.AreEqual(HouseholdAccountStatus.Active, account.AccountStatus);

        account.DeactivateHousehold();

        Assert.AreEqual(HouseholdAccountStatus.Inactive, account.AccountStatus);
    }

    // ---- Household -----------------------------------------------------------------------------------------

    [TestMethod]
    public void Household_AddDependent_AppendsThePositiveId()
    {
        var household = new Household();

        household.AddDependent(4);
        household.AddDependent(9);

        CollectionAssert.AreEqual(new[] { 4, 9 }, household.DependentMemberIds);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-3)]
    public void Household_AddDependent_NonPositiveIdIsRejected(int id)
    {
        var household = new Household();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => household.AddDependent(id));
        Assert.AreEqual(0, household.DependentMemberIds.Count);
    }

    [TestMethod]
    public void Household_RemoveDependent_RemovesOnlyThatIdAndIgnoresUnknownOnes()
    {
        var household = new Household { DependentMemberIds = new List<int> { 4, 9 } };

        household.RemoveDependent(4);
        household.RemoveDependent(77);

        CollectionAssert.AreEqual(new[] { 9 }, household.DependentMemberIds);
    }

    [TestMethod]
    public void Household_UpdateEmergencyContact_ReplacesNameAndPhone()
    {
        var household = new Household();

        household.UpdateEmergencyContact("Ann Lee", "5555550199");

        Assert.AreEqual("Ann Lee", household.EmergencyContactName);
        Assert.AreEqual("5555550199", household.EmergencyContactPhone);
    }

    [TestMethod]
    public void Household_GetHouseholdRoster_PutsTheGuardianFirstWithoutDuplicates()
    {
        var household = new Household { PrimaryGuardianId = 1, DependentMemberIds = new List<int> { 5, 1, 6, 5 } };

        CollectionAssert.AreEqual(new[] { 1, 5, 6 }, household.GetHouseholdRoster().ToList());
    }

    [TestMethod]
    public void Household_GetHouseholdRoster_WithNoDependentsIsJustTheGuardian()
    {
        var household = new Household { PrimaryGuardianId = 3 };

        CollectionAssert.AreEqual(new[] { 3 }, household.GetHouseholdRoster().ToList());
    }

    // ---- OptionalPhoneAttribute ----------------------------------------------------------------------------

    [TestMethod]
    [DataRow((string?)null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("555-555-0100")]
    [DataRow("(555) 555-0100")]
    [DataRow("+1 555 555 0100")]
    [DataRow("  5555550100  ")]
    public void OptionalPhone_BlankOrValidNumbers_AreValid(string? value)
    {
        Assert.IsTrue(new OptionalPhoneAttribute().IsValid(value));
    }

    [TestMethod]
    [DataRow("call me")]
    [DataRow("555-CALL-NOW")]
    [DataRow("12345<script>")]
    public void OptionalPhone_TextThatIsNotAPhoneNumber_IsInvalid(string value)
    {
        Assert.IsFalse(new OptionalPhoneAttribute().IsValid(value));
    }

    [TestMethod]
    public void OptionalPhone_NonStringValue_IsInvalid()
    {
        Assert.IsFalse(new OptionalPhoneAttribute().IsValid(5551234567L));
    }

    [TestMethod]
    public void OptionalPhone_WorksThroughTheValidatorOnUser()
    {
        var good = new User { Name = "Pat Lee", Email = "pat@x.test", Phone = "" };
        var bad = new User { Name = "Pat Lee", Email = "pat@x.test", Phone = "not a phone" };

        Assert.IsTrue(Validator.TryValidateObject(good, new ValidationContext(good), new List<ValidationResult>(), true));

        var results = new List<ValidationResult>();
        Assert.IsFalse(Validator.TryValidateObject(bad, new ValidationContext(bad), results, true));
        Assert.IsTrue(results.Any(r => r.MemberNames.Contains(nameof(User.Phone))));
    }

    [TestMethod]
    public void OptionalPhone_ErrorMessageNamesTheField()
    {
        var message = new OptionalPhoneAttribute().FormatErrorMessage("Phone");

        Assert.AreEqual("The Phone field is not a valid phone number.", message);
    }
}
