using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Wellness_Center_Management_System.Data;
using Wellness_Center_Management_System.Services;

namespace WCTests.Infrastructure;

// The services under test talk to SQL Server (transactions, filtered indexes, ExecuteUpdate), so the tests use a real LocalDB database.
// Each test class gets its own throw-away database; every test starts from empty tables, default facility rules and no audit actor.
// Tests run one at a time because AuditStore, AuditActor and FacilityRules are process-wide.
[TestClass]
public abstract class DbTestBase
{
    private const string Server = @"Server=(localdb)\MSSQLLocalDB;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True";
    private const string Prefix = "WCTests_";

    private static readonly object Gate = new();
    private static readonly Dictionary<Type, string> Databases = new();

    private string connectionString = string.Empty;

    protected IDbContextFactory<WellnessCenterContext> Factory { get; private set; } = null!;

    protected string ConnectionString => connectionString;

    // A fresh context. Tests should dispose it, or create a new one to prove data really reached the database.
    protected WellnessCenterContext NewContext() => Factory.CreateDbContext();

    [AssemblyInitialize]
    public static void DropLeftovers(TestContext _) => DropDatabases(onlyLeftovers: true);

    [AssemblyCleanup]
    public static void DropAll() => DropDatabases(onlyLeftovers: false);

    [TestInitialize]
    public async Task InitializeDatabaseAsync()
    {
        var type = GetType();
        bool created;
        string name;
        lock (Gate)
        {
            created = !Databases.TryGetValue(type, out name!);
            if (created)
            {
                name = $"{Prefix}{type.Name}_{Guid.NewGuid():N}"[..Math.Min(100, Prefix.Length + type.Name.Length + 33)];
                Databases[type] = name;
            }
        }

        connectionString = $"{Server};Database={name}";
        Factory = new TestDbContextFactory(connectionString);

        await using (var db = Factory.CreateDbContext())
        {
            if (created)
            {
                await db.Database.EnsureCreatedAsync();
            }
            else
            {
                await WipeAsync(db);
            }
        }

        AuditStore.Factory = Factory;
        AuditActor.Set(null);
        await using var rules = Factory.CreateDbContext();
        await FacilityRules.ReloadAsync(rules);
    }

    [TestCleanup]
    public void ResetProcessWideState()
    {
        AuditStore.Factory = null;
        AuditActor.Set(null);
    }

    private static async Task WipeAsync(WellnessCenterContext db)
    {
        var tables = db.Model.GetEntityTypes()
            .Where(t => t.GetTableName() is not null && t.BaseType is null)
            .Select(t => $"[{t.GetSchema() ?? "dbo"}].[{t.GetTableName()}]")
            .Distinct()
            .ToList();

        var sql = string.Concat(tables.Select(t => $"ALTER TABLE {t} NOCHECK CONSTRAINT ALL;\n"))
            + string.Concat(tables.Select(t => $"DELETE FROM {t};\n"))
            + string.Concat(tables.Select(t => $"ALTER TABLE {t} WITH CHECK CHECK CONSTRAINT ALL;\n"));

        await db.Database.ExecuteSqlRawAsync(sql);
    }

    private static void DropDatabases(bool onlyLeftovers)
    {
        SqlConnection.ClearAllPools();
        using var master = new SqlConnection($"{Server};Database=master");
        master.Open();

        var names = new List<string>();
        using (var list = master.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sys.databases WHERE name LIKE 'WCTests[_]%'";
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                names.Add(reader.GetString(0));
            }
        }

        foreach (var name in names)
        {
            if (!onlyLeftovers || !Databases.ContainsValue(name))
            {
                using var drop = master.CreateCommand();
                drop.CommandText = $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}];";
                drop.ExecuteNonQuery();
            }
        }
    }

    private sealed class TestDbContextFactory(string connectionString) : IDbContextFactory<WellnessCenterContext>
    {
        public WellnessCenterContext CreateContext() => CreateDbContext();

        public WellnessCenterContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<WellnessCenterContext>()
                .UseSqlServer(connectionString)
                .AddInterceptors(new AuditSaveInterceptor())
                .Options);
    }
}
