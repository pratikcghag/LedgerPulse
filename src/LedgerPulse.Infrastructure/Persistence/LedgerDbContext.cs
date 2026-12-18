using LedgerPulse.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace LedgerPulse.Infrastructure.Persistence;

public sealed class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    public DbSet<ErpInvoice> ErpInvoices => Set<ErpInvoice>();
    public DbSet<PaymentSettlement> PaymentSettlements => Set<PaymentSettlement>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ReconciliationRecord> ReconciliationRecords => Set<ReconciliationRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ErpInvoice>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.InvoiceNumber).HasMaxLength(64).IsRequired();
            b.Property(x => x.JobCode).HasMaxLength(64).IsRequired();
            b.Property(x => x.CustomerName).HasMaxLength(160).IsRequired();
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.Currency).HasMaxLength(8).IsRequired();
            b.HasIndex(x => x.InvoiceNumber);
        });

        modelBuilder.Entity<PaymentSettlement>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.ExternalTransactionId).HasMaxLength(128).IsRequired();
            b.Property(x => x.InvoiceNumber).HasMaxLength(64).IsRequired();
            b.Property(x => x.Gateway).HasMaxLength(48).IsRequired();
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.Currency).HasMaxLength(8).IsRequired();
            b.HasIndex(x => x.InvoiceNumber);
        });

        modelBuilder.Entity<LedgerEntry>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.CorrelationId).HasMaxLength(128).IsRequired();
            b.Property(x => x.DebitAccount).HasMaxLength(80).IsRequired();
            b.Property(x => x.CreditAccount).HasMaxLength(80).IsRequired();
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.Currency).HasMaxLength(8).IsRequired();
            b.Property(x => x.Description).HasMaxLength(256);
            b.HasIndex(x => x.PostedAtUtc);
        });

        modelBuilder.Entity<IdempotencyRecord>(b =>
        {
            b.HasKey(x => x.Key);
            b.Property(x => x.Key).HasMaxLength(128);
            b.Property(x => x.Endpoint).HasMaxLength(64).IsRequired();
            b.Property(x => x.PayloadHash).HasMaxLength(64).IsRequired();
            b.Property(x => x.ResultSummary).HasMaxLength(256);
        });

        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.EventType).HasMaxLength(128).IsRequired();
            b.Property(x => x.CorrelationId).HasMaxLength(128).IsRequired();
            b.Property(x => x.ConcurrencyVersion).IsConcurrencyToken();
            b.HasIndex(x => new { x.Status, x.NextAttemptAtUtc });
        });

        modelBuilder.Entity<ReconciliationRecord>(b =>
        {
            b.HasKey(x => x.Id);
            b.Property(x => x.InvoiceNumber).HasMaxLength(64).IsRequired();
            b.Property(x => x.JobCode).HasMaxLength(64);
            b.Property(x => x.CustomerName).HasMaxLength(160);
            b.Property(x => x.ErpAmount).HasPrecision(18, 2);
            b.Property(x => x.SettledAmount).HasPrecision(18, 2);
            b.Property(x => x.Variance).HasPrecision(18, 2);
            b.HasIndex(x => x.InvoiceNumber).IsUnique();
        });
    }
}
