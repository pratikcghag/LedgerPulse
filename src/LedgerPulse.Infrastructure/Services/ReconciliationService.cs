using System.Diagnostics;
using LedgerPulse.Core.Domain;
using LedgerPulse.Core.Services;
using LedgerPulse.Infrastructure.Persistence;
using LedgerPulse.Infrastructure.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Infrastructure.Services;

public sealed class ReconciliationService(
    LedgerDbContext db,
    IngestionService ingestion,
    OutboxDispatcher outboxDispatcher,
    ReconciliationEngine engine,
    ChaosEventGenerator chaosGenerator,
    LedgerMetrics metrics)
{
    private static int _batchSequence;

    public async Task<IReadOnlyList<ReconciliationRecord>> RunReconciliationAsync(CancellationToken ct = default)
    {
        using var activity = LedgerMetrics.ActivitySource.StartActivity("RunReconciliation");

        var invoices = await db.ErpInvoices.AsNoTracking().ToListAsync(ct);
        var settlements = await db.PaymentSettlements.AsNoTracking().ToListAsync(ct);
        var existing = await db.ReconciliationRecords.ToDictionaryAsync(x => x.InvoiceNumber, StringComparer.OrdinalIgnoreCase, ct);

        var computed = engine.Reconcile(invoices, settlements, existing);

        foreach (var record in computed)
        {
            if (existing.TryGetValue(record.InvoiceNumber, out var tracked))
            {
                if (tracked.Status == ReconciliationStatus.ResolvedManually
                    && tracked.ErpAmount == record.ErpAmount
                    && tracked.SettledAmount == record.SettledAmount)
                {
                    continue;
                }

                tracked.JobCode = record.JobCode;
                tracked.CustomerName = record.CustomerName;
                tracked.ErpAmount = record.ErpAmount;
                tracked.SettledAmount = record.SettledAmount;
                tracked.Variance = record.Variance;
                tracked.Status = record.Status;
                tracked.Diagnosis = record.Diagnosis;
                tracked.UpdatedAtUtc = DateTime.UtcNow;
            }
            else
            {
                db.ReconciliationRecords.Add(record);
                if (record.Status is ReconciliationStatus.AmountMismatch or ReconciliationStatus.MissingInPayment or ReconciliationStatus.MissingInErp)
                {
                    metrics.DiscrepanciesDetected.Add(1);
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return await GetReconciliationRecordsAsync(ct);
    }

    public async Task<bool> ResolveDiscrepancyAsync(Guid reconciliationId, string resolvedBy, string note, CancellationToken ct = default)
    {
        var rec = await db.ReconciliationRecords.FirstOrDefaultAsync(r => r.Id == reconciliationId, ct);
        if (rec is null || rec.Status is ReconciliationStatus.Matched or ReconciliationStatus.ResolvedManually)
            return false;

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Post an auditable adjusting double-entry journal if there is a non-zero variance
        if (rec.Variance != 0m)
        {
            var absVariance = Math.Abs(rec.Variance);
            db.LedgerEntries.Add(new LedgerEntry
            {
                CorrelationId = rec.InvoiceNumber,
                DebitAccount = rec.Variance < 0 ? "6150-GatewayFeesAndWriteOffs" : "1200-AccountsReceivable",
                CreditAccount = rec.Variance < 0 ? "1200-AccountsReceivable" : "2300-CustomerOverpaymentLiability",
                Amount = absVariance,
                Currency = "USD",
                Description = $"Manual reconciliation adjustment for {rec.InvoiceNumber}: {note}"
            });
        }

        rec.Status = ReconciliationStatus.ResolvedManually;
        rec.ResolvedBy = string.IsNullOrWhiteSpace(resolvedBy) ? "ops-lead" : resolvedBy;
        rec.ResolutionNote = note;
        rec.ResolvedAtUtc = DateTime.UtcNow;
        rec.UpdatedAtUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<ChaosRunReport> RunChaosBurstAsync(int invoiceCount = 35, int? seed = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var batchNum = Interlocked.Increment(ref _batchSequence);
        var effectiveSeed = seed ?? (1000 + batchNum * 37);

        var commands = chaosGenerator.GenerateBurst(invoiceCount, effectiveSeed, batchNum);
        int accepted = 0, duplicates = 0;

        foreach (var cmd in commands)
        {
            IngestionResult res;
            if (cmd.Invoice is not null)
            {
                res = await ingestion.IngestInvoiceAsync(
                    cmd.IdempotencyKey, cmd.Invoice, cmd.SimulateTransientFailure, cmd.SimulatePermanentFailure, ct);
            }
            else if (cmd.Settlement is not null)
            {
                res = await ingestion.IngestSettlementAsync(
                    cmd.IdempotencyKey, cmd.Settlement, cmd.SimulateTransientFailure, cmd.SimulatePermanentFailure, ct);
            }
            else
            {
                continue;
            }

            if (res.Outcome == IngestionOutcome.Accepted) accepted++;
            else if (res.Outcome == IngestionOutcome.DuplicateBlocked) duplicates++;
        }

        // Drain outbox across 3 retry cycles so transient failures recover and permanent failures land in DLQ
        int processed = 0, dlq = 0;
        for (var cycle = 0; cycle < 4; cycle++)
        {
            var batch = await outboxDispatcher.ProcessDueMessagesAsync(ignoreBackoffForSimulation: true, batchSize: 200, ct: ct);
            processed += batch.Processed;
            dlq += batch.DeadLettered;
            if (batch.Processed == 0 && batch.Retried == 0 && batch.DeadLettered == 0)
                break;
        }

        await RunReconciliationAsync(ct);
        var summary = await GetDashboardSummaryAsync(ct);
        sw.Stop();

        return new ChaosRunReport(
            effectiveSeed,
            commands.Count,
            accepted,
            duplicates,
            processed,
            dlq,
            summary.DiscrepancyCount,
            summary.ParityPercent,
            sw.ElapsedMilliseconds);
    }

    public async Task ResetAllDataAsync(CancellationToken ct = default)
    {
        db.ReconciliationRecords.RemoveRange(db.ReconciliationRecords);
        db.OutboxMessages.RemoveRange(db.OutboxMessages);
        db.IdempotencyRecords.RemoveRange(db.IdempotencyRecords);
        db.LedgerEntries.RemoveRange(db.LedgerEntries);
        db.PaymentSettlements.RemoveRange(db.PaymentSettlements);
        db.ErpInvoices.RemoveRange(db.ErpInvoices);
        await db.SaveChangesAsync(ct);
        IngestionService.ResetDuplicatesBlockedCounter();
    }

    public async Task<DashboardSummary> GetDashboardSummaryAsync(CancellationToken ct = default)
    {
        var invoices = await db.ErpInvoices.AsNoTracking().ToListAsync(ct);
        var settlements = await db.PaymentSettlements.AsNoTracking().ToListAsync(ct);
        var ledgerEntries = await db.LedgerEntries.AsNoTracking().ToListAsync(ct);
        var recs = await db.ReconciliationRecords.AsNoTracking().ToListAsync(ct);
        var outbox = await db.OutboxMessages.AsNoTracking().ToListAsync(ct);

        var erpVol = invoices.Sum(x => x.Amount);
        var settledVol = settlements.Sum(x => x.Amount);
        var matched = recs.Count(r => r.Status == ReconciliationStatus.Matched);
        var resolved = recs.Count(r => r.Status == ReconciliationStatus.ResolvedManually);
        var discrepancies = recs.Count(r => r.Status is ReconciliationStatus.AmountMismatch or ReconciliationStatus.MissingInPayment or ReconciliationStatus.MissingInErp);

        var parity = recs.Count == 0
            ? 100.0
            : Math.Round((double)(matched + resolved) / recs.Count * 100.0, 1);

        return new DashboardSummary(
            TotalInvoices: invoices.Count,
            TotalSettlements: settlements.Count,
            TotalLedgerEntries: ledgerEntries.Count,
            TotalErpVolume: erpVol,
            TotalSettledVolume: settledVol,
            TotalNetVariance: settledVol - erpVol,
            ParityPercent: parity,
            MatchedCount: matched,
            DiscrepancyCount: discrepancies,
            ResolvedCount: resolved,
            DuplicatesBlocked: IngestionService.DuplicatesBlockedTotal,
            OutboxPending: outbox.Count(o => o.Status == OutboxStatus.Pending),
            OutboxProcessed: outbox.Count(o => o.Status == OutboxStatus.Processed),
            OutboxDeadLettered: outbox.Count(o => o.Status == OutboxStatus.DeadLettered),
            IsLedgerBalanced: ReconciliationEngine.VerifyDoubleEntryBalance(ledgerEntries));
    }

    public async Task<List<OutboxMessage>> GetRecentOutboxMessagesAsync(int take = 25, CancellationToken ct = default) =>
        await db.OutboxMessages.AsNoTracking()
            .OrderByDescending(x => x.Status == OutboxStatus.DeadLettered)
            .ThenByDescending(x => x.CreatedAtUtc)
            .Take(take)
            .ToListAsync(ct);

    public async Task<List<ReconciliationRecord>> GetReconciliationRecordsAsync(CancellationToken ct = default)
    {
        var items = await db.ReconciliationRecords.AsNoTracking().ToListAsync(ct);
        return items
            .OrderByDescending(x => x.Status != ReconciliationStatus.Matched && x.Status != ReconciliationStatus.ResolvedManually)
            .ThenByDescending(x => Math.Abs(x.Variance))
            .ThenBy(x => x.InvoiceNumber, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
