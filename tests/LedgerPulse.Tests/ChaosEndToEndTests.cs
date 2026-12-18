using LedgerPulse.Core.Domain;
using LedgerPulse.Core.Services;
using LedgerPulse.Infrastructure.Persistence;
using LedgerPulse.Infrastructure.Services;
using LedgerPulse.Infrastructure.Telemetry;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LedgerPulse.Tests;

public sealed class ChaosEndToEndTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly LedgerDbContext _db;
    private readonly ReconciliationService _service;

    public ChaosEndToEndTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new LedgerDbContext(options);
        _db.Database.EnsureCreated();

        var metrics = new LedgerMetrics();
        var ingestion = new IngestionService(_db, metrics);
        var dispatcher = new OutboxDispatcher(_db, metrics, NullLogger<OutboxDispatcher>.Instance);
        _service = new ReconciliationService(_db, ingestion, dispatcher, new ReconciliationEngine(), new ChaosEventGenerator(), metrics);
    }

    [Fact]
    public async Task RunChaosBurst_KeepsDoubleEntryBalancedBlocksDuplicatesAndAllowsResolution()
    {
        var report = await _service.RunChaosBurstAsync(invoiceCount: 30, seed: 2026);
        var summary = await _service.GetDashboardSummaryAsync();

        Assert.True(report.Accepted > 30);
        Assert.True(report.DuplicatesBlocked > 0);
        Assert.True(report.DiscrepanciesDetected > 0);
        Assert.True(summary.IsLedgerBalanced);

        var openIssue = (await _service.GetReconciliationRecordsAsync())
            .First(r => r.Status is ReconciliationStatus.AmountMismatch or ReconciliationStatus.MissingInPayment or ReconciliationStatus.MissingInErp);

        var entriesBefore = await _db.LedgerEntries.CountAsync();
        var resolved = await _service.ResolveDiscrepancyAsync(openIssue.Id, "qa-lead", "Gateway fee write-off");
        var entriesAfter = await _db.LedgerEntries.CountAsync();

        Assert.True(resolved);
        Assert.Equal(entriesBefore + 1, entriesAfter);
        Assert.True((await _service.GetDashboardSummaryAsync()).IsLedgerBalanced);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
