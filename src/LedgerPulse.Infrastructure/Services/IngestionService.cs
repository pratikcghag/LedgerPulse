using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LedgerPulse.Core.Domain;
using LedgerPulse.Infrastructure.Persistence;
using LedgerPulse.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Infrastructure.Services;

public sealed class IngestionService(LedgerDbContext db, LedgerMetrics metrics)
{
    private static int _duplicatesBlockedCounter;
    public static int DuplicatesBlockedTotal => Volatile.Read(ref _duplicatesBlockedCounter);
    public static void ResetDuplicatesBlockedCounter() => Interlocked.Exchange(ref _duplicatesBlockedCounter, 0);

    public async Task<IngestionResult> IngestInvoiceAsync(
        string idempotencyKey,
        ErpInvoice invoice,
        bool simulateTransientFailure = false,
        bool simulatePermanentFailure = false,
        CancellationToken ct = default)
    {
        using var activity = LedgerMetrics.ActivitySource.StartActivity("IngestErpInvoice");
        activity?.SetTag("invoice.number", invoice.InvoiceNumber);
        activity?.SetTag("idempotency.key", idempotencyKey);

        var payloadJson = JsonSerializer.Serialize(new
        {
            invoice.InvoiceNumber,
            invoice.JobCode,
            invoice.CustomerName,
            invoice.Amount,
            invoice.Currency
        });
        var payloadHash = ComputeSha256(payloadJson);

        var existing = await db.IdempotencyRecords.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Key == idempotencyKey, ct);

        if (existing is not null)
        {
            if (!string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
            {
                return new IngestionResult(
                    IngestionOutcome.IdempotencyConflict,
                    idempotencyKey,
                    $"Idempotency key '{idempotencyKey}' was previously used with a different payload.");
            }

            Interlocked.Increment(ref _duplicatesBlockedCounter);
            metrics.DuplicatesBlocked.Add(1);
            return new IngestionResult(IngestionOutcome.DuplicateBlocked, idempotencyKey, "Duplicate ERP invoice blocked safely.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            Key = idempotencyKey,
            Endpoint = "POST /api/ingest/invoice",
            PayloadHash = payloadHash,
            ResultSummary = $"Invoice {invoice.InvoiceNumber} (${invoice.Amount:N2})"
        });

        db.ErpInvoices.Add(invoice);

        // Double-entry accrual: Debit Accounts Receivable, Credit Job Revenue
        db.LedgerEntries.Add(new LedgerEntry
        {
            CorrelationId = invoice.InvoiceNumber,
            DebitAccount = "1200-AccountsReceivable",
            CreditAccount = "4000-JobRevenue",
            Amount = decimal.Round(invoice.Amount, 2, MidpointRounding.AwayFromZero),
            Currency = invoice.Currency,
            Description = $"ERP Invoice {invoice.InvoiceNumber} ({invoice.JobCode})"
        });

        // Transactional Outbox written in the exact same ACID transaction
        db.OutboxMessages.Add(new OutboxMessage
        {
            EventType = "ErpInvoicePosted",
            CorrelationId = invoice.InvoiceNumber,
            PayloadJson = payloadJson,
            SimulateTransientFailure = simulateTransientFailure,
            SimulatePermanentFailure = simulatePermanentFailure
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        metrics.EventsIngested.Add(1, new KeyValuePair<string, object?>("source", "erp"));
        return new IngestionResult(IngestionOutcome.Accepted, idempotencyKey, $"Accepted ERP invoice {invoice.InvoiceNumber}.", invoice.Id);
    }

    public async Task<IngestionResult> IngestSettlementAsync(
        string idempotencyKey,
        PaymentSettlement settlement,
        bool simulateTransientFailure = false,
        bool simulatePermanentFailure = false,
        CancellationToken ct = default)
    {
        using var activity = LedgerMetrics.ActivitySource.StartActivity("IngestPaymentSettlement");
        activity?.SetTag("invoice.number", settlement.InvoiceNumber);
        activity?.SetTag("idempotency.key", idempotencyKey);

        var payloadJson = JsonSerializer.Serialize(new
        {
            settlement.InvoiceNumber,
            settlement.Gateway,
            settlement.Amount,
            settlement.Currency
        });
        var payloadHash = ComputeSha256(payloadJson);

        var existing = await db.IdempotencyRecords.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Key == idempotencyKey, ct);

        if (existing is not null)
        {
            if (!string.Equals(existing.PayloadHash, payloadHash, StringComparison.Ordinal))
            {
                return new IngestionResult(
                    IngestionOutcome.IdempotencyConflict,
                    idempotencyKey,
                    $"Idempotency key '{idempotencyKey}' was previously used with a different payload.");
            }

            Interlocked.Increment(ref _duplicatesBlockedCounter);
            metrics.DuplicatesBlocked.Add(1);
            return new IngestionResult(IngestionOutcome.DuplicateBlocked, idempotencyKey, "Duplicate payment webhook blocked safely.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        db.IdempotencyRecords.Add(new IdempotencyRecord
        {
            Key = idempotencyKey,
            Endpoint = "POST /api/ingest/settlement",
            PayloadHash = payloadHash,
            ResultSummary = $"Settlement {settlement.InvoiceNumber} (${settlement.Amount:N2})"
        });

        db.PaymentSettlements.Add(settlement);

        // Double-entry cash receipt: Debit Cash/Clearing, Credit Accounts Receivable
        db.LedgerEntries.Add(new LedgerEntry
        {
            CorrelationId = settlement.InvoiceNumber,
            DebitAccount = $"1010-CashClearing-{settlement.Gateway}",
            CreditAccount = "1200-AccountsReceivable",
            Amount = decimal.Round(settlement.Amount, 2, MidpointRounding.AwayFromZero),
            Currency = settlement.Currency,
            Description = $"Gateway settlement {settlement.ExternalTransactionId} for {settlement.InvoiceNumber}"
        });

        db.OutboxMessages.Add(new OutboxMessage
        {
            EventType = "PaymentSettled",
            CorrelationId = settlement.InvoiceNumber,
            PayloadJson = payloadJson,
            SimulateTransientFailure = simulateTransientFailure,
            SimulatePermanentFailure = simulatePermanentFailure
        });

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        metrics.EventsIngested.Add(1, new KeyValuePair<string, object?>("source", "gateway"));
        return new IngestionResult(IngestionOutcome.Accepted, idempotencyKey, $"Accepted settlement for {settlement.InvoiceNumber}.", settlement.Id);
    }

    private static string ComputeSha256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }
}
