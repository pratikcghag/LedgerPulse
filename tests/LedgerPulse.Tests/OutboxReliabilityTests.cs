using LedgerPulse.Core.Domain;
using LedgerPulse.Infrastructure.Persistence;
using LedgerPulse.Infrastructure.Services;
using LedgerPulse.Infrastructure.Telemetry;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LedgerPulse.Tests;

public sealed class OutboxReliabilityTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly LedgerDbContext _db;
    private readonly OutboxDispatcher _dispatcher;

    public OutboxReliabilityTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new LedgerDbContext(options);
        _db.Database.EnsureCreated();
        _dispatcher = new OutboxDispatcher(_db, new LedgerMetrics(), NullLogger<OutboxDispatcher>.Instance);
    }

    [Fact]
    public async Task OutboxDispatcher_TransientFailure_RetriesAndSucceedsOnSecondAttempt()
    {
        var msg = new OutboxMessage
        {
            EventType = "ErpInvoicePosted",
            CorrelationId = "INV-RETRY-1",
            PayloadJson = "{}",
            SimulateTransientFailure = true
        };
        _db.OutboxMessages.Add(msg);
        await _db.SaveChangesAsync();

        var firstPass = await _dispatcher.ProcessDueMessagesAsync(ignoreBackoffForSimulation: true);
        Assert.Equal(1, firstPass.Retried);
        Assert.Equal(0, firstPass.Processed);

        var secondPass = await _dispatcher.ProcessDueMessagesAsync(ignoreBackoffForSimulation: true);
        Assert.Equal(1, secondPass.Processed);

        var updated = await _db.OutboxMessages.SingleAsync();
        Assert.Equal(OutboxStatus.Processed, updated.Status);
        Assert.Equal(2, updated.Attempts);
        Assert.Equal(3, updated.ConcurrencyVersion);
    }

    [Fact]
    public async Task OutboxDispatcher_PermanentFailure_MovesToDlqAndSupportsManualReplay()
    {
        var msg = new OutboxMessage
        {
            EventType = "ErpInvoicePosted",
            CorrelationId = "INV-DLQ-1",
            PayloadJson = "{}",
            MaxAttempts = 3,
            SimulatePermanentFailure = true
        };
        _db.OutboxMessages.Add(msg);
        await _db.SaveChangesAsync();

        for (var i = 0; i < 3; i++)
        {
            await _dispatcher.ProcessDueMessagesAsync(ignoreBackoffForSimulation: true);
        }

        var dlqMsg = await _db.OutboxMessages.SingleAsync();
        Assert.Equal(OutboxStatus.DeadLettered, dlqMsg.Status);
        Assert.Equal(3, dlqMsg.Attempts);

        var replayed = await _dispatcher.ReplayDeadLetterAsync(dlqMsg.Id);
        Assert.True(replayed);

        var postReplay = await _dispatcher.ProcessDueMessagesAsync(ignoreBackoffForSimulation: true);
        Assert.Equal(1, postReplay.Processed);
        Assert.Equal(OutboxStatus.Processed, (await _db.OutboxMessages.SingleAsync()).Status);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
