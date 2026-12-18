using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Models;
using WCTests.Accounts;
using WCTests.Infrastructure;

namespace WCTests.Api;

[TestClass]
public sealed class EntityEndpointsTests : DbTestBase
{
    [TestMethod]
    public async Task GetEndpoints_FilterUserTypesAndReturnNotFoundForTheWrongRuntimeType()
    {
        await using var db = NewContext();
        var member = await AccountsTestData.AddMemberAsync(db, "Mia Member");
        var staff = await AccountsTestData.AddStaffAsync(db, "Manager", name: "Sam Staff");
        var plain = await AccountsTestData.AddPlainUserAsync(db, "Pat Plain");
        await using var host = await EntityApiHost.StartAsync(Factory);

        using var membersResponse = await host.Client.GetAsync("/members/");
        using var usersResponse = await host.Client.GetAsync("/users/");
        using var staffAtUserRoute = await host.Client.GetAsync($"/users/{staff.UserId}");
        using var memberAtUserRoute = await host.Client.GetAsync($"/users/{member.UserId}");
        using var memberById = await host.Client.GetAsync($"/members/{member.UserId}");
        using var missingMember = await host.Client.GetAsync($"/members/{int.MaxValue}");
        using var plainById = await host.Client.GetAsync($"/users/{plain.UserId}");

        Assert.AreEqual(HttpStatusCode.OK, membersResponse.StatusCode);
        var memberRows = await membersResponse.Content.ReadFromJsonAsync<List<Member>>();
        Assert.IsNotNull(memberRows);
        CollectionAssert.AreEqual(new[] { member.UserId }, memberRows.Select(m => m.UserId).ToArray());

        Assert.AreEqual(HttpStatusCode.OK, usersResponse.StatusCode);
        var userRows = await usersResponse.Content.ReadFromJsonAsync<List<User>>();
        Assert.IsNotNull(userRows);
        CollectionAssert.AreEqual(new[] { plain.UserId }, userRows.Select(u => u.UserId).ToArray());
        Assert.AreEqual(HttpStatusCode.NotFound, staffAtUserRoute.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, memberAtUserRoute.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, memberById.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, missingMember.StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, plainById.StatusCode);
    }

    [TestMethod]
    public async Task CreateUpdateAndDeleteEndpointsValidateIdsAndEntityFields()
    {
        await using var host = await EntityApiHost.StartAsync(Factory);

        using var nonzeroId = await host.Client.PostAsJsonAsync("/members/", new Member
        {
            UserId = 99,
            Name = "Invalid ID",
            Email = "id@example.test",
            DateOfBirth = new DateTime(1990, 1, 1)
        });
        using var invalidName = await host.Client.PostAsJsonAsync("/members/", new Member
        {
            Name = "X",
            Email = "name@example.test",
            DateOfBirth = new DateTime(1990, 1, 1)
        });
        using var invalidEnum = await host.Client.PostAsJsonAsync("/members/", new Member
        {
            Name = "Invalid Status",
            Email = "status@example.test",
            DateOfBirth = new DateTime(1990, 1, 1),
            MembershipStatus = (MemberMembershipStatus)999
        });

        Assert.AreEqual(HttpStatusCode.BadRequest, nonzeroId.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidName.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidEnum.StatusCode);

        using var created = await host.Client.PostAsJsonAsync("/members/", new Member
        {
            UserId = 0,
            Name = "Ari Member",
            Email = "ari@example.test",
            UserType = "Staff",
            DateOfBirth = new DateTime(1990, 1, 1)
        });
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        Assert.IsNotNull(created.Headers.Location);
        var member = await created.Content.ReadFromJsonAsync<Member>();
        Assert.IsNotNull(member);
        Assert.IsTrue(member.UserId > 0);
        Assert.AreEqual("Member", member.UserType);

        using var mismatchedId = await host.Client.PutAsJsonAsync($"/members/{member.UserId}", new Member
        {
            UserId = member.UserId + 1,
            Name = "Conflict",
            Email = "conflict@example.test",
            DateOfBirth = member.DateOfBirth
        });
        using var invalidUpdate = await host.Client.PutAsJsonAsync($"/members/{member.UserId}", new Member
        {
            UserId = member.UserId,
            Name = "X",
            Email = "invalid-update@example.test",
            DateOfBirth = member.DateOfBirth
        });
        Assert.AreEqual(HttpStatusCode.BadRequest, mismatchedId.StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidUpdate.StatusCode);

        using var updated = await host.Client.PutAsJsonAsync($"/members/{member.UserId}", new Member
        {
            UserId = member.UserId,
            Name = "Ari Updated",
            Email = member.Email,
            UserType = "Staff",
            DateOfBirth = member.DateOfBirth,
            MembershipStatus = MemberMembershipStatus.Holding
        });
        Assert.AreEqual(HttpStatusCode.NoContent, updated.StatusCode);
        await using (var verify = NewContext())
        {
            var saved = await verify.Members.SingleAsync(m => m.UserId == member.UserId);
            Assert.AreEqual("Ari Updated", saved.Name);
            Assert.AreEqual(MemberMembershipStatus.Holding, saved.MembershipStatus);
            Assert.AreEqual("Member", saved.UserType);
        }

        using var missingUpdate = await host.Client.PutAsJsonAsync($"/members/{int.MaxValue}", new Member
        {
            Name = "Missing",
            Email = "missing@example.test",
            DateOfBirth = member.DateOfBirth
        });
        using var missingDelete = await host.Client.DeleteAsync($"/members/{int.MaxValue}");
        using var deleted = await host.Client.DeleteAsync($"/members/{member.UserId}");
        using var missing = await host.Client.GetAsync($"/members/{member.UserId}");
        Assert.AreEqual(HttpStatusCode.NotFound, missingUpdate.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, missingDelete.StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [TestMethod]
    public async Task Create_WithRequiredColumnsSetToNull_ReportsEachMissingProperty()
    {
        await using var host = await EntityApiHost.StartAsync(Factory);

        using var content = new StringContent("{\"name\":null,\"email\":null,\"dateOfBirth\":\"1990-01-01T00:00:00\"}", System.Text.Encoding.UTF8, "application/json");
        using var response = await host.Client.PostAsync("/members/", content);
        var body = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        StringAssert.Contains(body, "Name is required.");
        StringAssert.Contains(body, "Email is required.");
    }

    private sealed class EntityApiHost(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public static async Task<EntityApiHost> StartAsync(IDbContextFactory<WellnessCenterContext> factory)
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Services.AddScoped<WellnessCenterContext>(_ => factory.CreateDbContext());

            var app = builder.Build();
            MapEntityEndpoints<User>(app, "/users", "User");
            MapEntityEndpoints<Member>(app, "/members", "Member");
            await app.StartAsync();

            return new EntityApiHost(app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
        }

        private static void MapEntityEndpoints<TEntity>(WebApplication app, string path, string userType)
            where TEntity : class
        {
            var assembly = Assembly.Load("Wellness Center Core API");
            var endpointType = assembly.GetType("Wellness_Center_Core_API.EntityEndpoints", throwOnError: true)!;
            var mapMethod = endpointType.GetMethod("MapEntityEndpoints", BindingFlags.Public | BindingFlags.Static)!;
            mapMethod.MakeGenericMethod(typeof(TEntity)).Invoke(null, new object[] { app, path, userType });
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
