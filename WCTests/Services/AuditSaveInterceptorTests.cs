using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Models;
using Wellness_Center_Management_System.Services;
using WCTests.Infrastructure;

namespace WCTests.Services;

[TestClass]
public sealed class AuditSaveInterceptorTests : DbTestBase
{
    private async Task<List<AuditLog>> AllRowsAsync()
    {
        await using var db = NewContext();
        return await db.AuditLogs.AsNoTracking().OrderBy(a => a.AuditId).ToListAsync();
    }

    [TestMethod]
    public async Task AsyncAdd_WatchedMember_RecordsCreatedAndRedactsSecrets()
    {
        await using var db = NewContext();
        var member = new Member
        {
            Name = "Alice Audit",
            Email = "alice.audit@example.test",
            AccessCardId = "CARD-SECRET-123",
            PasswordHash = "PASSWORD-SECRET-456",
            DateOfBirth = new DateTime(1990, 1, 1)
        };
        db.Members.Add(member);

        await db.SaveChangesAsync();

        var row = (await AllRowsAsync()).Single();
        Assert.AreEqual(AuditCategory.Membership, row.Category);
        Assert.AreEqual(AuditSeverity.Info, row.Severity);
        Assert.AreEqual("MemberAdded", row.Action);
        Assert.AreEqual("Member", row.TargetType);
        Assert.AreEqual(member.UserId.ToString(), row.TargetId);
        Assert.AreEqual($"Member {member.UserId} created", row.Summary);
        Assert.IsTrue(row.Details!.Contains("Name: Alice Audit"));
        Assert.IsTrue(row.Details.Contains("AccessCardId: (hidden)"));
        Assert.IsTrue(row.Details.Contains("PasswordHash: (hidden)"));
        Assert.IsFalse(row.Details.Contains("CARD-SECRET-123"));
        Assert.IsFalse(row.Details.Contains("PASSWORD-SECRET-456"));
    }

    [TestMethod]
    public async Task SyncUpdate_WatchedMember_RecordsPropertyChangesAndRedactsSecrets()
    {
        Member member;
        using (var db = NewContext())
        {
            member = new Member
            {
                Name = "Before Name",
                Email = "sync.update@example.test",
                AccessCardId = "OLD-CARD",
                PasswordHash = "OLD-PASSWORD",
                DateOfBirth = new DateTime(1990, 1, 1)
            };
            db.Members.Add(member);
            db.SaveChanges();

            AuditActor.Set(new AuditActorInfo(7, "Audit Manager", "Manager", "10.1.2.3"));
            member.Name = "After Name";
            member.AccessCardId = "NEW-CARD";
            member.PasswordHash = "NEW-PASSWORD";

            db.SaveChanges();
        }

        var rows = await AllRowsAsync();
        var row = rows.Single(r => r.Action == "MemberModified");
        Assert.AreEqual(AuditCategory.Membership, row.Category);
        Assert.AreEqual(member.UserId.ToString(), row.TargetId);
        Assert.AreEqual("Audit Manager", row.ActorName);
        Assert.AreEqual("Manager", row.ActorRole);
        Assert.AreEqual("10.1.2.3", row.IpAddress);
        Assert.IsTrue(row.Details!.Contains("Name: Before Name → After Name"));
        Assert.IsTrue(row.Details.Contains("AccessCardId: changed"));
        Assert.IsTrue(row.Details.Contains("PasswordHash: changed"));
        Assert.IsFalse(row.Details.Contains("OLD-CARD"));
        Assert.IsFalse(row.Details.Contains("NEW-CARD"));
        Assert.IsFalse(row.Details.Contains("OLD-PASSWORD"));
        Assert.IsFalse(row.Details.Contains("NEW-PASSWORD"));
    }

    [TestMethod]
    public async Task AsyncDelete_WatchedAmenity_RecordsWarningAndKey()
    {
        await using var db = NewContext();
        var amenity = new Amenity
        {
            Name = "Temporary Sauna",
            Description = "Out of service",
            Capacity = 12
        };
        db.Amenities.Add(amenity);
        await db.SaveChangesAsync();

        db.Amenities.Remove(amenity);
        await db.SaveChangesAsync();

        var rows = await AllRowsAsync();
        var row = rows.Single(r => r.Action == "AmenityDeleted");
        Assert.AreEqual(AuditCategory.Settings, row.Category);
        Assert.AreEqual(AuditSeverity.Warning, row.Severity);
        Assert.AreEqual("Amenity", row.TargetType);
        Assert.AreEqual(amenity.AmenityId.ToString(), row.TargetId);
        Assert.AreEqual($"Amenity {amenity.AmenityId} deleted", row.Summary);
        Assert.IsTrue(row.Details!.Contains("Name: Temporary Sauna"));
    }

    [TestMethod]
    public async Task UnwatchedUserAndUnchangedMember_AreNotAudited()
    {
        await using var db = NewContext();
        db.Users.Add(new User
        {
            Name = "Unwatched Person",
            Email = "unwatched@example.test",
            UserType = "User"
        });
        await db.SaveChangesAsync();

        var member = new Member
        {
            Name = "No Change",
            Email = "no.change@example.test",
            DateOfBirth = new DateTime(1990, 1, 1)
        };
        db.Members.Add(member);
        await db.SaveChangesAsync();

        var rowsAfterAdd = await AllRowsAsync();
        Assert.AreEqual(1, rowsAfterAdd.Count);

        member.Name = member.Name;
        await db.SaveChangesAsync();

        var rowsAfterNoOp = await AllRowsAsync();
        Assert.AreEqual(1, rowsAfterNoOp.Count);
        Assert.AreEqual("MemberAdded", rowsAfterNoOp[0].Action);
    }

    [TestMethod]
    public async Task AsyncSaveFailure_DoesNotFlushCollectedDraft()
    {
        await using var db = NewContext();
        db.Amenities.Add(new Amenity { Name = "Unique Pool", Capacity = 10 });
        await db.SaveChangesAsync();

        db.Amenities.Add(new Amenity { Name = "Unique Pool", Capacity = 10 });
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => db.SaveChangesAsync());

        var rows = await AllRowsAsync();
        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual("AmenityAdded", rows[0].Action);
    }

    [TestMethod]
    public async Task SyncSaveFailure_DoesNotFlushCollectedDraft()
    {
        await using var db = NewContext();
        db.Amenities.Add(new Amenity { Name = "Unique Gym", Capacity = 10 });
        await db.SaveChangesAsync();

        db.Amenities.Add(new Amenity { Name = "Unique Gym", Capacity = 10 });
        Assert.ThrowsExactly<DbUpdateException>(() => db.SaveChanges());

        var rows = await AllRowsAsync();
        Assert.AreEqual(1, rows.Count);
        Assert.AreEqual("AmenityAdded", rows[0].Action);
    }

    [TestMethod]
    public async Task SaveWithNoAuditStore_DoesNotWriteAuditRows()
    {
        AuditStore.Factory = null;
        await using var db = NewContext();

        db.Members.Add(new Member
        {
            Name = "No Store",
            Email = "no.store@example.test",
            DateOfBirth = new DateTime(1990, 1, 1)
        });
        await db.SaveChangesAsync();

        Assert.AreEqual(0, (await AllRowsAsync()).Count);
    }
}
