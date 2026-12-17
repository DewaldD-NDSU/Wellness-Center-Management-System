using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Infrastructure;

namespace WCTests.Data;

// The model configuration in WellnessCenterContext: inheritance, query filters, unique indexes, delete behaviour, precision and
// the append-only audit guard. The constraint tests run against the real database so the SQL Server behaviour is what is proven.
[TestClass]
public sealed class WellnessCenterContextTests : DbTestBase
{
    // ---- Model metadata (no rows needed) -----------------------------------------------------------------

    private static bool HasUniqueIndex(Microsoft.EntityFrameworkCore.Metadata.IEntityType entity, params string[] properties) =>
        entity.GetIndexes().Any(i => i.IsUnique && i.Properties.Select(p => p.Name).SequenceEqual(properties));

    [TestMethod]
    public void Model_User_UsesUserTypeAsDiscriminatorForTheThreeSubtypes()
    {
        using var db = NewContext();
        var user = db.Model.FindEntityType(typeof(User))!;

        Assert.AreEqual("UserType", user.FindDiscriminatorProperty()!.Name);
        Assert.AreEqual("Member", db.Model.FindEntityType(typeof(Member))!.GetDiscriminatorValue());
        Assert.AreEqual("Staff", db.Model.FindEntityType(typeof(Staff))!.GetDiscriminatorValue());
        Assert.AreEqual("HouseholdAccount", db.Model.FindEntityType(typeof(HouseholdAccount))!.GetDiscriminatorValue());
    }

    [TestMethod]
    public void Model_UniqueIndexes_AreDeclared()
    {
        using var db = NewContext();

        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(User))!, "Email"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(User))!, "KeyFobId"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(GuestDayPass))!, "PassCode"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(Amenity))!, "Name"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(OperatingHours))!, "AmenityId", "Day"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(StaffCertification))!, "StaffId", "Name"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(RoleRequirement))!, "Role", "Certification"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(PolicyDocument))!, "DocumentType", "Version"));
        Assert.IsTrue(HasUniqueIndex(db.Model.FindEntityType(typeof(Notification))!, "UserId", "DedupeKey"));
    }

    [TestMethod]
    public void Model_KeyFobAndDedupeIndexes_AreFilteredToNonNullValues()
    {
        using var db = NewContext();

        var fob = db.Model.FindEntityType(typeof(User))!.GetIndexes().Single(i => i.Properties.Any(p => p.Name == "KeyFobId"));
        var dedupe = db.Model.FindEntityType(typeof(Notification))!.GetIndexes().Single(i => i.IsUnique);

        Assert.AreEqual("[KeyFobId] IS NOT NULL", fob.GetFilter());
        Assert.AreEqual("[DedupeKey] IS NOT NULL", dedupe.GetFilter());
    }

    [TestMethod]
    public void Model_OperatingHoursIndex_HasNoFilterSoFacilityRowsAreUniquePerDay()
    {
        using var db = NewContext();

        var index = db.Model.FindEntityType(typeof(OperatingHours))!.GetIndexes().Single(i => i.IsUnique);

        Assert.IsNull(index.GetFilter());
    }

    [TestMethod]
    public void Model_PricesUseTwoDecimalPlaces()
    {
        using var db = NewContext();

        var plan = db.Model.FindEntityType(typeof(MembershipPlan))!.FindProperty(nameof(MembershipPlan.Price))!;
        var service = db.Model.FindEntityType(typeof(ServiceCatalog))!.FindProperty(nameof(ServiceCatalog.Price))!;

        Assert.AreEqual(18, plan.GetPrecision());
        Assert.AreEqual(2, plan.GetScale());
        Assert.AreEqual(18, service.GetPrecision());
        Assert.AreEqual(2, service.GetScale());
    }

    [TestMethod]
    public void Model_AuditLogEnums_AreStoredAsText()
    {
        using var db = NewContext();
        var audit = db.Model.FindEntityType(typeof(AuditLog))!;

        Assert.AreEqual(typeof(string), audit.FindProperty(nameof(AuditLog.Category))!.GetProviderClrType());
        Assert.AreEqual(30, audit.FindProperty(nameof(AuditLog.Category))!.GetMaxLength());
        Assert.AreEqual(typeof(string), audit.FindProperty(nameof(AuditLog.Severity))!.GetProviderClrType());
        Assert.AreEqual(20, audit.FindProperty(nameof(AuditLog.Severity))!.GetMaxLength());
        Assert.AreEqual(typeof(string), db.Model.FindEntityType(typeof(FacilityCheckIn))!
            .FindProperty(nameof(FacilityCheckIn.Credential))!.GetProviderClrType());
    }

    [TestMethod]
    public void Model_EverySetIsExposed()
    {
        using var db = NewContext();

        Assert.IsNotNull(db.Users);
        Assert.IsNotNull(db.Members);
        Assert.IsNotNull(db.Staff);
        Assert.IsNotNull(db.HouseholdAccounts);
        Assert.IsNotNull(db.Notifications);
        Assert.IsNotNull(db.NotificationDeliveries);
        Assert.IsNotNull(db.NotificationPreferences);
        Assert.IsNotNull(db.FacilitySettings);
        Assert.IsNotNull(db.RoleRequirements);
    }

    // ---- Inheritance --------------------------------------------------------------------------------------

    [TestMethod]
    public async Task Users_StoredInOneTable_ComeBackAsTheirOwnTypes()
    {
        await using (var db = NewContext())
        {
            var guardian = await DataTestData.AddMemberAsync(db);
            await DataTestData.AddStaffAsync(db);
            var household = new Household
            {
                PrimaryGuardianId = guardian.UserId,
                Address = "1 Main Street",
                EmergencyContactName = "Contact",
                EmergencyContactPhone = "5555550100"
            };
            db.Households.Add(household);
            await db.SaveChangesAsync();
            db.Users.Add(new HouseholdAccount
            {
                Name = "Household",
                Email = "household@data.test",
                UserType = "HouseholdAccount",
                HouseholdId = household.HouseholdId,
                PrimaryGuardianId = guardian.UserId
            });
            await db.SaveChangesAsync();
        }

        await using var read = NewContext();
        var all = await read.Users.ToListAsync();

        Assert.AreEqual(3, all.Count);
        Assert.AreEqual(1, all.OfType<Member>().Count());
        Assert.AreEqual(1, all.OfType<Staff>().Count());
        Assert.AreEqual(1, all.OfType<HouseholdAccount>().Count());
        Assert.AreEqual(1, await read.Members.CountAsync());
        Assert.AreEqual(1, await read.Staff.CountAsync());
        Assert.AreEqual(1, await read.HouseholdAccounts.CountAsync());
    }

    [TestMethod]
    public async Task Users_DiscriminatorColumn_HoldsTheUserType()
    {
        await using (var db = NewContext())
        {
            await DataTestData.AddMemberAsync(db);
            await DataTestData.AddStaffAsync(db);
        }

        await using var read = NewContext();
        var types = await read.Database.SqlQueryRaw<string>("SELECT [UserType] AS [Value] FROM [Users] ORDER BY [UserType]").ToListAsync();

        CollectionAssert.AreEqual(new[] { "Member", "Staff" }, types);
    }

    [TestMethod]
    public async Task Users_BaseUserType_IsStoredAndReadBack()
    {
        await using (var db = NewContext())
        {
            db.Users.Add(new User { Name = "Plain", Email = "plain@data.test", UserType = "User" });
            await db.SaveChangesAsync();
        }

        await using var read = NewContext();
        var user = await read.Users.SingleAsync();

        Assert.AreEqual(typeof(User), user.GetType());
    }

    // ---- Unique indexes -----------------------------------------------------------------------------------

    [TestMethod]
    public async Task DuplicateEmail_IsRejected()
    {
        await using var db = NewContext();
        await DataTestData.AddMemberAsync(db, email: "same@data.test");

        db.Staff.Add(new Staff { Name = "Other", Email = "same@data.test", Role = "Manager", UserType = "Staff" });

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task DuplicateKeyFob_IsRejected()
    {
        await using var db = NewContext();
        await DataTestData.AddMemberAsync(db, keyFobId: "FOB-1");

        db.Members.Add(new Member { Name = "Other", Email = "other@data.test", KeyFobId = "FOB-1", UserType = "Member", DateOfBirth = new DateTime(1990, 1, 1) });

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task ManyUsersWithoutAKeyFob_AreAllowed()
    {
        await using var db = NewContext();
        await DataTestData.AddMemberAsync(db);
        await DataTestData.AddMemberAsync(db);
        await DataTestData.AddStaffAsync(db);

        Assert.AreEqual(3, await db.Users.CountAsync(u => u.KeyFobId == null));
    }

    [TestMethod]
    public async Task DuplicateAmenityName_IsRejected()
    {
        await using var db = NewContext();
        await DataTestData.AddAmenityAsync(db, "Pool");

        db.Amenities.Add(new Amenity { Name = "Pool" });

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task OperatingHours_FacilityWideDayCanOnlyAppearOnce()
    {
        await using var db = NewContext();
        db.OperatingHours.Add(new OperatingHours { Day = DayOfWeek.Monday, OpensAt = TimeSpan.FromHours(6), ClosesAt = TimeSpan.FromHours(22) });
        await db.SaveChangesAsync();

        db.OperatingHours.Add(new OperatingHours { Day = DayOfWeek.Monday, OpensAt = TimeSpan.FromHours(8), ClosesAt = TimeSpan.FromHours(20) });

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task OperatingHours_SameDayForFacilityAndAmenity_IsAllowed()
    {
        await using var db = NewContext();
        var amenity = await DataTestData.AddAmenityAsync(db);
        db.OperatingHours.AddRange(
            new OperatingHours { Day = DayOfWeek.Monday, OpensAt = TimeSpan.FromHours(6), ClosesAt = TimeSpan.FromHours(22) },
            new OperatingHours { AmenityId = amenity.AmenityId, Day = DayOfWeek.Monday, OpensAt = TimeSpan.FromHours(9), ClosesAt = TimeSpan.FromHours(18) });

        await db.SaveChangesAsync();

        Assert.AreEqual(2, await db.OperatingHours.CountAsync());
    }

    [TestMethod]
    public async Task DuplicateGuestPassCode_IsRejected()
    {
        await using var db = NewContext();
        db.GuestDayPasses.Add(new GuestDayPass { GuestName = "A", Email = "a@data.test", VisitDate = DateTime.Today, PassCode = "GP-AAAA-1111" });
        await db.SaveChangesAsync();

        db.GuestDayPasses.Add(new GuestDayPass { GuestName = "B", Email = "b@data.test", VisitDate = DateTime.Today, PassCode = "GP-AAAA-1111" });

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task DuplicateCertificationForOnePerson_IsRejectedButAnotherPersonIsFine()
    {
        await using var db = NewContext();
        var first = await DataTestData.AddStaffAsync(db);
        var second = await DataTestData.AddStaffAsync(db);
        db.StaffCertifications.Add(new StaffCertification { StaffId = first.UserId, Name = "CPR" });
        await db.SaveChangesAsync();

        db.StaffCertifications.Add(new StaffCertification { StaffId = second.UserId, Name = "CPR" });
        await db.SaveChangesAsync();

        db.StaffCertifications.Add(new StaffCertification { StaffId = first.UserId, Name = "CPR" });
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task DuplicateRoleRequirement_IsRejected()
    {
        await using var db = NewContext();
        db.RoleRequirements.Add(new RoleRequirement { Role = "Personal Trainer", Certification = "CPR" });
        await db.SaveChangesAsync();

        db.RoleRequirements.Add(new RoleRequirement { Role = "Personal Trainer", Certification = "CPR" });

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task PolicyDocument_VersionIsUsedOncePerType()
    {
        await using var db = NewContext();
        await DataTestData.AddPolicyDocumentAsync(db, "Facility Waiver", "1.0");
        await DataTestData.AddPolicyDocumentAsync(db, "Facility Waiver", "2.0");
        await DataTestData.AddPolicyDocumentAsync(db, "Code of Conduct", "1.0");

        db.PolicyDocuments.Add(new PolicyDocument { DocumentType = "Facility Waiver", Version = "1.0", Body = "Again." });

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [TestMethod]
    public async Task Notification_DedupeKeyIsUsedOncePerPerson()
    {
        await using var db = NewContext();
        var a = await DataTestData.AddMemberAsync(db);
        var b = await DataTestData.AddMemberAsync(db);
        db.Notifications.Add(new Notification { UserId = a.UserId, Subject = "S", Body = "B", DedupeKey = "reminder-1" });
        await db.SaveChangesAsync();

        // The same key for someone else, and any number of messages without a key, are fine.
        db.Notifications.AddRange(
            new Notification { UserId = b.UserId, Subject = "S", Body = "B", DedupeKey = "reminder-1" },
            new Notification { UserId = a.UserId, Subject = "S", Body = "B" },
            new Notification { UserId = a.UserId, Subject = "S", Body = "B" });
        await db.SaveChangesAsync();

        db.Notifications.Add(new Notification { UserId = a.UserId, Subject = "S", Body = "B", DedupeKey = "reminder-1" });
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    // ---- Relationships ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task DeletingAPlan_ClearsItFromItsMembers()
    {
        int memberId;
        await using (var db = NewContext())
        {
            var plan = await DataTestData.AddPlanAsync(db);
            memberId = (await DataTestData.AddMemberAsync(db, planId: plan.PlanId)).UserId;
            db.MembershipPlans.Remove(plan);
            await db.SaveChangesAsync();
        }

        await using var read = NewContext();
        var member = await read.Members.SingleAsync(m => m.UserId == memberId);

        Assert.IsNull(member.MembershipPlanId);
        Assert.AreEqual(0, await read.MembershipPlans.CountAsync());
    }

    [TestMethod]
    public async Task DeletingAnAmenity_RemovesItsHoursAndClosures()
    {
        await using (var db = NewContext())
        {
            var amenity = await DataTestData.AddAmenityAsync(db);
            db.OperatingHours.Add(new OperatingHours { AmenityId = amenity.AmenityId, Day = DayOfWeek.Friday, OpensAt = TimeSpan.FromHours(6), ClosesAt = TimeSpan.FromHours(20) });
            db.FacilityClosures.Add(new FacilityClosure { AmenityId = amenity.AmenityId, Date = DateTime.Today, Reason = "Repair" });
            db.FacilityClosures.Add(new FacilityClosure { Date = DateTime.Today.AddDays(1), Reason = "Holiday" });
            await db.SaveChangesAsync();

            db.Amenities.Remove(amenity);
            await db.SaveChangesAsync();
        }

        await using var read = NewContext();

        Assert.AreEqual(0, await read.OperatingHours.CountAsync());
        Assert.AreEqual(1, await read.FacilityClosures.CountAsync());
        Assert.AreEqual("Holiday", (await read.FacilityClosures.SingleAsync()).Reason);
    }

    [TestMethod]
    public async Task DeletingASignedPolicyDocument_IsBlocked()
    {
        await using var db = NewContext();
        var member = await DataTestData.AddMemberAsync(db);
        var document = await DataTestData.AddPolicyDocumentAsync(db);
        db.PolicyConsents.Add(new PolicyConsent
        {
            MemberId = member.UserId,
            DocumentType = document.DocumentType,
            Version = document.Version,
            PolicyDocumentId = document.DocumentId,
            SignedTimestamp = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        await using var other = NewContext();
        other.PolicyDocuments.Remove(await other.PolicyDocuments.SingleAsync());

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => other.SaveChangesAsync());
    }

    [TestMethod]
    public async Task DeletingAnUnsignedPolicyDocument_Works()
    {
        await using var db = NewContext();
        var document = await DataTestData.AddPolicyDocumentAsync(db);

        db.PolicyDocuments.Remove(document);
        await db.SaveChangesAsync();

        Assert.AreEqual(0, await db.PolicyDocuments.CountAsync());
    }

    // ---- Value storage ------------------------------------------------------------------------------------

    [TestMethod]
    public async Task ListsAndMoney_RoundTrip()
    {
        int planId;
        int householdId;
        await using (var db = NewContext())
        {
            var guardian = await DataTestData.AddMemberAsync(db);
            var plan = new MembershipPlan
            {
                PlanName = "Gold",
                TierLevel = 2,
                Price = 19.99m,
                IncludedBenefits = new List<string> { "Pool", "Sauna" }
            };
            db.MembershipPlans.Add(plan);
            var household = new Household
            {
                PrimaryGuardianId = guardian.UserId,
                Address = "1 Main Street",
                EmergencyContactName = "Contact",
                EmergencyContactPhone = "5555550100",
                DependentMemberIds = new List<int> { 4, 5, 6 }
            };
            db.Households.Add(household);
            await db.SaveChangesAsync();
            planId = plan.PlanId;
            householdId = household.HouseholdId;
        }

        await using var read = NewContext();
        var savedPlan = await read.MembershipPlans.SingleAsync(p => p.PlanId == planId);
        var savedHousehold = await read.Households.SingleAsync(h => h.HouseholdId == householdId);

        Assert.AreEqual(19.99m, savedPlan.Price);
        CollectionAssert.AreEqual(new[] { "Pool", "Sauna" }, savedPlan.IncludedBenefits);
        CollectionAssert.AreEqual(new[] { 4, 5, 6 }, savedHousehold.DependentMemberIds);
    }

    [TestMethod]
    public async Task AuditEnums_AreWrittenAsText()
    {
        await using (var db = NewContext())
        {
            db.AuditLogs.Add(new AuditLog
            {
                Category = AuditCategory.Financial,
                Severity = AuditSeverity.Warning,
                Action = "Test",
                Summary = "A summary",
                Hash = "h"
            });
            await db.SaveChangesAsync();
        }

        await using var read = NewContext();
        var category = await read.Database.SqlQueryRaw<string>("SELECT [Category] AS [Value] FROM [AuditLogs] WHERE [Action] = 'Test'").SingleAsync();
        var severity = await read.Database.SqlQueryRaw<string>("SELECT [Severity] AS [Value] FROM [AuditLogs] WHERE [Action] = 'Test'").SingleAsync();
        var saved = await read.AuditLogs.SingleAsync(a => a.Action == "Test");

        Assert.AreEqual("Financial", category);
        Assert.AreEqual("Warning", severity);
        Assert.AreEqual(AuditCategory.Financial, saved.Category);
        Assert.AreEqual(AuditSeverity.Warning, saved.Severity);
    }

    [TestMethod]
    public async Task BillingRecord_RowVersion_StopsTwoPeopleChangingTheSameCharge()
    {
        int id;
        await using (var db = NewContext())
        {
            var member = await DataTestData.AddMemberAsync(db);
            var record = new BillingRecord { MemberId = member.UserId, Amount = 10m, PaymentToken = "tok" };
            db.BillingRecords.Add(record);
            await db.SaveChangesAsync();
            id = record.TransactionId;
        }

        await using var first = NewContext();
        await using var second = NewContext();
        var a = await first.BillingRecords.SingleAsync(b => b.TransactionId == id);
        var b = await second.BillingRecords.SingleAsync(x => x.TransactionId == id);

        a.Description = "First change";
        await first.SaveChangesAsync();
        b.Description = "Second change";

        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    // ---- Cancelled sessions are hidden by default ---------------------------------------------------------

    [TestMethod]
    public async Task ProgramSessions_CancelledOnesAreHiddenUnlessFiltersAreIgnored()
    {
        await using (var db = NewContext())
        {
            var staff = await DataTestData.AddStaffAsync(db);
            var service = await DataTestData.AddServiceAsync(db);
            await DataTestData.AddSessionAsync(db, service.ServiceId, staff.UserId);
            await DataTestData.AddSessionAsync(db, service.ServiceId, staff.UserId, cancelled: true);
        }

        await using var read = NewContext();

        Assert.AreEqual(1, await read.ProgramSessions.CountAsync());
        Assert.IsFalse(await read.ProgramSessions.AnyAsync(s => s.IsCancelled));
        Assert.AreEqual(2, await read.ProgramSessions.IgnoreQueryFilters().CountAsync());
        var cancelled = await read.ProgramSessions.IgnoreQueryFilters().SingleAsync(s => s.IsCancelled);
        Assert.AreEqual("Instructor unavailable", cancelled.CancellationReason);
    }

    [TestMethod]
    public async Task ProgramSession_CancellingIt_RemovesItFromNormalQueries()
    {
        int sessionId;
        await using (var db = NewContext())
        {
            var staff = await DataTestData.AddStaffAsync(db);
            var service = await DataTestData.AddServiceAsync(db);
            sessionId = (await DataTestData.AddSessionAsync(db, service.ServiceId, staff.UserId)).SessionId;
        }

        await using var db2 = NewContext();
        Assert.AreEqual(1, await db2.ProgramSessions.CountAsync(s => s.SessionId == sessionId));

        var session = await db2.ProgramSessions.SingleAsync(s => s.SessionId == sessionId);
        session.IsCancelled = true;
        await db2.SaveChangesAsync();

        await using var db3 = NewContext();
        Assert.AreEqual(0, await db3.ProgramSessions.CountAsync(s => s.SessionId == sessionId));
    }

    // ---- Append-only audit trail --------------------------------------------------------------------------

    private async Task<long> AddAuditRowAsync()
    {
        await using var db = NewContext();
        var row = new AuditLog { Category = AuditCategory.System, Action = "Seeded", Summary = "Original", Hash = "h1" };
        db.AuditLogs.Add(row);
        await db.SaveChangesAsync();
        return row.AuditId;
    }

    [TestMethod]
    public async Task AuditTrail_AddingRows_IsAllowed()
    {
        var id = await AddAuditRowAsync();

        await using var db = NewContext();
        db.AuditLogs.Add(new AuditLog { Category = AuditCategory.Security, Action = "Second", Summary = "Another", Hash = "h2", PreviousHash = "h1" });
        await db.SaveChangesAsync();

        Assert.AreEqual(2, await db.AuditLogs.CountAsync());
        Assert.IsTrue(id > 0);
    }

    [TestMethod]
    public async Task AuditTrail_ChangingARow_IsRefusedAsync()
    {
        var id = await AddAuditRowAsync();

        await using var db = NewContext();
        var row = await db.AuditLogs.SingleAsync(a => a.AuditId == id);
        row.Summary = "Tampered";

        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.AreEqual("Audit records can't be changed or deleted.", error.Message);

        await using var read = NewContext();
        Assert.AreEqual("Original", (await read.AuditLogs.SingleAsync(a => a.AuditId == id)).Summary);
    }

    [TestMethod]
    public async Task AuditTrail_DeletingARow_IsRefusedAsync()
    {
        var id = await AddAuditRowAsync();

        await using var db = NewContext();
        db.AuditLogs.Remove(await db.AuditLogs.SingleAsync(a => a.AuditId == id));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => db.SaveChangesAsync());

        await using var read = NewContext();
        Assert.AreEqual(1, await read.AuditLogs.CountAsync());
    }

    [TestMethod]
    public async Task AuditTrail_ChangingARow_IsRefusedSynchronously()
    {
        var id = await AddAuditRowAsync();

        await using var db = NewContext();
        var row = await db.AuditLogs.SingleAsync(a => a.AuditId == id);
        row.Summary = "Tampered";

        Assert.ThrowsExactly<InvalidOperationException>(() => db.SaveChanges());
    }

    [TestMethod]
    public async Task AuditTrail_DeletingARow_IsRefusedSynchronously()
    {
        var id = await AddAuditRowAsync();

        await using var db = NewContext();
        db.AuditLogs.Remove(await db.AuditLogs.SingleAsync(a => a.AuditId == id));

        Assert.ThrowsExactly<InvalidOperationException>(() => db.SaveChanges());
    }

    [TestMethod]
    public async Task AuditTrail_ReadingRows_DoesNotBlockOtherChanges()
    {
        await AddAuditRowAsync();

        await using var db = NewContext();
        _ = await db.AuditLogs.ToListAsync();
        var member = await DataTestData.AddMemberAsync(db);
        member.Name = "Renamed";

        await db.SaveChangesAsync();

        Assert.AreEqual("Renamed", (await db.Members.AsNoTracking().SingleAsync(m => m.UserId == member.UserId)).Name);
    }
}
