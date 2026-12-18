namespace LedgerPulse.Core.Domain;

public enum OutboxStatus
{
    Pending = 0,
    Processed = 1,
    DeadLettered = 2
}

public enum ReconciliationStatus
{
    Matched = 0,
    AmountMismatch = 1,
    MissingInPayment = 2,
    MissingInErp = 3,
    ResolvedManually = 4
}

public enum IngestionOutcome
{
    Accepted = 0,
    DuplicateBlocked = 1,
    IdempotencyConflict = 2
}

public sealed class ErpInvoice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string InvoiceNumber { get; set; } = string.Empty;
    public string JobCode { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public DateTime IssuedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class PaymentSettlement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ExternalTransactionId { get; set; } = string.Empty;
    public string InvoiceNumber { get; set; } = string.Empty;
    public string Gateway { get; set; } = "Stripe";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public DateTime SettledAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class LedgerEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string CorrelationId { get; set; } = string.Empty;
    public string DebitAccount { get; set; } = string.Empty;
    public string CreditAccount { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "USD";
    public string Description { get; set; } = string.Empty;
    public DateTime PostedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class IdempotencyRecord
{
    public string Key { get; set; } = string.Empty;
    public string Endpoint { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string ResultSummary { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string EventType { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public OutboxStatus Status { get; set; } = OutboxStatus.Pending;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public bool SimulateTransientFailure { get; set; }
    public bool SimulatePermanentFailure { get; set; }
    public string? LastError { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAtUtc { get; set; }
}

public sealed class ReconciliationRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string InvoiceNumber { get; set; } = string.Empty;
    public string JobCode { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public decimal ErpAmount { get; set; }
    public decimal SettledAmount { get; set; }
    public decimal Variance { get; set; }
    public ReconciliationStatus Status { get; set; }
    public string Diagnosis { get; set; } = string.Empty;
    public string? ResolvedBy { get; set; }
    public string? ResolutionNote { get; set; }
    public DateTime? ResolvedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
}

public sealed record IngestionResult(
    IngestionOutcome Outcome,
    string IdempotencyKey,
    string Message,
    Guid? EntityId = null);

public sealed record DashboardSummary(
    int TotalInvoices,
    int TotalSettlements,
    int TotalLedgerEntries,
    decimal TotalErpVolume,
    decimal TotalSettledVolume,
    decimal TotalNetVariance,
    double ParityPercent,
    int MatchedCount,
    int DiscrepancyCount,
    int ResolvedCount,
    int DuplicatesBlocked,
    int OutboxPending,
    int OutboxProcessed,
    int OutboxDeadLettered,
    bool IsLedgerBalanced);

public sealed record ChaosRunReport(
    int Seed,
    int EventsAttempted,
    int Accepted,
    int DuplicatesBlocked,
    int OutboxProcessed,
    int OutboxDeadLettered,
    int DiscrepanciesDetected,
    double ParityPercent,
    long ElapsedMilliseconds);
