using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace LedgerPulse.Infrastructure.Telemetry;

public sealed class LedgerMetrics
{
    public const string ServiceName = "LedgerPulse";

    public static readonly ActivitySource ActivitySource = new(ServiceName, "1.0.0");
    public static readonly Meter Meter = new(ServiceName, "1.0.0");

    public Counter<long> EventsIngested { get; } = Meter.CreateCounter<long>("ledgerpulse.events.ingested", description: "Total ERP and payment events accepted.");
    public Counter<long> DuplicatesBlocked { get; } = Meter.CreateCounter<long>("ledgerpulse.idempotency.duplicates_blocked", description: "Duplicate events blocked by idempotency keys.");
    public Counter<long> OutboxProcessed { get; } = Meter.CreateCounter<long>("ledgerpulse.outbox.processed", description: "Transactional outbox messages successfully dispatched.");
    public Counter<long> OutboxDeadLettered { get; } = Meter.CreateCounter<long>("ledgerpulse.outbox.dead_lettered", description: "Outbox messages moved to DLQ after exhausting retries.");
    public Counter<long> DiscrepanciesDetected { get; } = Meter.CreateCounter<long>("ledgerpulse.reconciliation.discrepancies", description: "Reconciliation variances flagged.");
}
