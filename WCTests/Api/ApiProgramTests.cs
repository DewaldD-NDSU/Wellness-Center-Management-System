using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using WCTests.Infrastructure;

namespace WCTests.Api;

// Runs the Core API's real Program.cs. Its entry point is internal and a second "Program" exists in the web project,
// so the generic factory is created by reflection.
[TestClass]
public sealed class ApiProgramTests : DbTestBase
{
    private static readonly Type Entry = Assembly.Load(new AssemblyName("Wellness Center Core API")).GetType("Program", throwOnError: true)!;

    private sealed class Host(object factory) : IDisposable
    {
        public TestServer Server => (TestServer)factory.GetType().GetProperty("Server")!.GetValue(factory)!;

        public void Dispose() => ((IDisposable)factory).Dispose();

        public async Task<HttpContext> SendAsync(string path, string host = "localhost", IPAddress? remote = null, bool setRemote = true)
        {
            return await Server.SendAsync(context =>
            {
                context.Request.Method = "GET";
                context.Request.Path = path;
                context.Request.Host = new HostString(host);
                context.Connection.RemoteIpAddress = setRemote ? remote ?? IPAddress.Loopback : null;
            });
        }
    }

    private Host Start(string environment = "Development", string? port = null)
    {
        var factory = Activator.CreateInstance(typeof(WebApplicationFactory<>).MakeGenericType(Entry))!;
        var configured = factory.GetType().GetMethod("WithWebHostBuilder")!.Invoke(factory, new object[]
        {
            (Action<IWebHostBuilder>)(builder =>
            {
                builder.UseEnvironment(environment);
                builder.UseSetting("ConnectionStrings:DefaultConnection", ConnectionString);
                if (port is not null)
                {
                    builder.UseSetting("LocalApi:Port", port);
                }

                builder.ConfigureLogging(logging => logging.ClearProviders());
            })
        })!;
        return new Host(configured);
    }

    private static Exception Startup(Func<object> start)
    {
        var thrown = Assert.Throws<Exception>(() => start());
        return thrown is TargetInvocationException { InnerException: { } inner } ? inner : thrown;
    }

    [TestMethod]
    public async Task LocalRequests_ReachTheEntityEndpoints()
    {
        using var host = Start();

        var context = await host.SendAsync("/members/");

        Assert.AreEqual(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task LoopbackAddressesAndIpv6_AreAcceptedAsLocalHosts()
    {
        using var host = Start();

        foreach (var name in new[] { "127.0.0.1", "[::1]", "LOCALHOST" })
        {
            var context = await host.SendAsync("/members/", name, name == "[::1]" ? IPAddress.IPv6Loopback : IPAddress.Loopback);
            Assert.AreEqual(StatusCodes.Status200OK, context.Response.StatusCode, name);
        }
    }

    [TestMethod]
    public async Task RemoteClients_AreForbidden()
    {
        using var host = Start();

        var context = await host.SendAsync("/members/", remote: IPAddress.Parse("203.0.113.9"));

        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task UnknownClientAddress_IsForbidden()
    {
        using var host = Start();

        var context = await host.SendAsync("/members/", setRemote: false);

        Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [TestMethod]
    public async Task NonLocalHostHeaders_AreForbidden()
    {
        using var host = Start();

        foreach (var name in new[] { "example.com", "203.0.113.9" })
        {
            var context = await host.SendAsync("/members/", name);
            Assert.AreEqual(StatusCodes.Status403Forbidden, context.Response.StatusCode, name);
        }
    }

    [TestMethod]
    public async Task OpenApiDocument_IsPublishedForLocalRequests()
    {
        using var host = Start();

        var context = await host.SendAsync("/openapi/v1.json");

        Assert.AreEqual(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [TestMethod]
    public void OutsideDevelopment_TheApiRefusesToStart()
    {
        using var host = Start("Production");

        var error = Startup(() => host.Server);

        Assert.IsInstanceOfType<InvalidOperationException>(error);
        StringAssert.Contains(error.Message, "cannot run outside Development");
    }

    [TestMethod]
    [DataRow("0")]
    [DataRow("65536")]
    [DataRow("-5")]
    public void AnOutOfRangePort_IsRejected(string port)
    {
        using var host = Start(port: port);

        var error = Startup(() => host.Server);

        Assert.IsInstanceOfType<InvalidOperationException>(error);
        StringAssert.Contains(error.Message, "LocalApi:Port");
    }

    [TestMethod]
    public async Task ACustomValidPort_IsAccepted()
    {
        using var host = Start(port: "6123");

        var context = await host.SendAsync("/members/");

        Assert.AreEqual(StatusCodes.Status200OK, context.Response.StatusCode);
    }
}
