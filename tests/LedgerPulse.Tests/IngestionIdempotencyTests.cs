using LedgerPulse.Core.Domain;
using LedgerPulse.Infrastructure.Persistence;
using LedgerPulse.Infrastructure.Services;
using LedgerPulse.Infrastructure.Telemetry;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Tests;

public sealed class IngestionIdempotencyTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly LedgerDbContext _db;
    private readonly IngestionService _sut;

    public IngestionIdempotencyTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        var options = new DbContextOptionsBuilder<LedgerDbContext>()
            .UseSqlite(_connection)
            .Options;
        _db = new LedgerDbContext(options);
        _db.Database.EnsureCreated();
        _sut = new IngestionService(_db, new LedgerMetrics());
    }

    [Fact]
    public async Task IngestInvoice_WritesInvoiceLedgerAndOutboxAtomically()
    {
        var invoice = new ErpInvoice
        {
            InvoiceNumber = "INV-ACID-01",
            JobCode = "JOB-99",
            CustomerName = "Vanguard MRO",
            Amount = 4250.00m
        };

        var result = await _sut.IngestInvoiceAsync("key-acid-01", invoice);

        Assert.Equal(IngestionOutcome.Accepted, result.Outcome);
        Assert.Equal(1, await _db.ErpInvoices.CountAsync());
        Assert.Equal(1, await _db.LedgerEntries.CountAsync());
        Assert.Equal(1, await _db.OutboxMessages.CountAsync());
        Assert.Equal(1, await _db.IdempotencyRecords.CountAsync());
    }

    [Fact]
    public async Task IngestInvoice_DuplicateReplayWithIdenticalPayload_IsBlockedSafely()
    {
        var invoice1 = new ErpInvoice { InvoiceNumber = "INV-DUP-01", JobCode = "JOB-10", CustomerName = "Apex", Amount = 900.00m };
        var invoice2 = new ErpInvoice { InvoiceNumber = "INV-DUP-01", JobCode = "JOB-10", CustomerName = "Apex", Amount = 900.00m };

        var first = await _sut.IngestInvoiceAsync("dup-key-1", invoice1);
        var second = await _sut.IngestInvoiceAsync("dup-key-1", invoice2);

        Assert.Equal(IngestionOutcome.Accepted, first.Outcome);
        Assert.Equal(IngestionOutcome.DuplicateBlocked, second.Outcome);
        Assert.Equal(1, await _db.ErpInvoices.CountAsync());
        Assert.Equal(1, await _db.LedgerEntries.CountAsync());
    }

    [Fact]
    public async Task IngestInvoice_SameKeyDifferentPayload_ReturnsIdempotencyConflict()
    {
        var invoice1 = new ErpInvoice { InvoiceNumber = "INV-CONFLICT-01", JobCode = "JOB-10", CustomerName = "Apex", Amount = 900.00m };
        var mutated = new ErpInvoice { InvoiceNumber = "INV-CONFLICT-01", JobCode = "JOB-10", CustomerName = "Apex", Amount = 950.00m };

        await _sut.IngestInvoiceAsync("conflict-key-1", invoice1);
        var second = await _sut.IngestInvoiceAsync("conflict-key-1", mutated);

        Assert.Equal(IngestionOutcome.IdempotencyConflict, second.Outcome);
        Assert.Equal(1, await _db.ErpInvoices.CountAsync());
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
