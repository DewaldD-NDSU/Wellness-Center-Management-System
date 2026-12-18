using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Wellness_Center_Management_System.Data;
using WCTests.Billing;

namespace WCTests.Infrastructure;

// A context factory whose contexts throw Fault from SaveChanges once it is set. Register it in place of the real factory, load the
// page, then arm it to exercise a page's "saving failed" handling against the real database.
internal sealed class FaultyFactory(IDbContextFactory<WellnessCenterContext> inner) : IDbContextFactory<WellnessCenterContext>
{
    private readonly FaultInterceptor interceptor = new();

    public Exception? Fault
    {
        get => interceptor.Fault;
        set => interceptor.Fault = value;
    }

    public WellnessCenterContext CreateDbContext()
    {
        using var sample = inner.CreateDbContext();
        return BillingTestData.ContextWith(sample, interceptor);
    }

    private sealed class FaultInterceptor : SaveChangesInterceptor
    {
        public Exception? Fault { get; set; }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
            Fault is null ? result : throw Fault;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            Fault is null ? ValueTask.FromResult(result) : throw Fault;
    }
}
