using LedgerPulse.Core.Domain;
using LedgerPulse.Core.Services;

namespace LedgerPulse.Tests;

public sealed class ReconciliationEngineTests
{
    private readonly ReconciliationEngine _engine = new();

    [Fact]
    public void Reconcile_ExactMatch_MarksMatchedWithZeroVariance()
    {
        var invoices = new[]
        {
            new ErpInvoice { InvoiceNumber = "INV-1001", JobCode = "JOB-01", CustomerName = "Apex Fab", Amount = 1250.75m }
        };
        var settlements = new[]
        {
            new PaymentSettlement { ExternalTransactionId = "TXN-1", InvoiceNumber = "INV-1001", Amount = 1250.75m }
        };

        var results = _engine.Reconcile(invoices, settlements);

        var rec = Assert.Single(results);
        Assert.Equal(ReconciliationStatus.Matched, rec.Status);
        Assert.Equal(0m, rec.Variance);
    }

    [Fact]
    public void Reconcile_ShortPaidInvoice_FlagsPennyExactNegativeVariance()
    {
        var invoices = new[]
        {
            new ErpInvoice { InvoiceNumber = "INV-1002", JobCode = "JOB-02", CustomerName = "Meridian", Amount = 1000.00m }
        };
        var settlements = new[]
        {
            new PaymentSettlement { ExternalTransactionId = "TXN-2", InvoiceNumber = "INV-1002", Amount = 970.70m }
        };

        var results = _engine.Reconcile(invoices, settlements);

        var rec = Assert.Single(results);
        Assert.Equal(ReconciliationStatus.AmountMismatch, rec.Status);
        Assert.Equal(-29.30m, rec.Variance);
        Assert.Contains("short-paid", rec.Diagnosis, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Reconcile_MissingSettlementAndOrphanPayment_AreClassifiedSeparately()
    {
        var invoices = new[]
        {
            new ErpInvoice { InvoiceNumber = "INV-MISSING-PAY", JobCode = "JOB-03", CustomerName = "NorthStar", Amount = 500.00m }
        };
        var settlements = new[]
        {
            new PaymentSettlement { ExternalTransactionId = "TXN-ORPHAN", InvoiceNumber = "INV-ORPHAN", Amount = 320.50m }
        };

        var results = _engine.Reconcile(invoices, settlements);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.InvoiceNumber == "INV-MISSING-PAY" && r.Status == ReconciliationStatus.MissingInPayment && r.Variance == -500.00m);
        Assert.Contains(results, r => r.InvoiceNumber == "INV-ORPHAN" && r.Status == ReconciliationStatus.MissingInErp && r.Variance == 320.50m);
    }

    [Fact]
    public void VerifyDoubleEntryBalance_RejectsZeroOrNegativeEntries()
    {
        var valid = new[]
        {
            new LedgerEntry { DebitAccount = "1200-AR", CreditAccount = "4000-Rev", Amount = 100.00m }
        };
        var invalid = new[]
        {
            new LedgerEntry { DebitAccount = "1200-AR", CreditAccount = "4000-Rev", Amount = 0m }
        };

        Assert.True(ReconciliationEngine.VerifyDoubleEntryBalance(valid));
        Assert.False(ReconciliationEngine.VerifyDoubleEntryBalance(invalid));
    }
}
