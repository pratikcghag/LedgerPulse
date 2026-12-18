using LedgerPulse.Core.Domain;

namespace LedgerPulse.Core.Services;

/// <summary>
/// Pure, deterministic reconciliation engine.
/// Matches ERP job-cost invoices against payment gateway settlements with penny-exact decimal arithmetic.
/// </summary>
public sealed class ReconciliationEngine
{
    public IReadOnlyList<ReconciliationRecord> Reconcile(
        IEnumerable<ErpInvoice> invoices,
        IEnumerable<PaymentSettlement> settlements,
        IReadOnlyDictionary<string, ReconciliationRecord>? existingRecords = null)
    {
        var invoiceByNumber = invoices
            .GroupBy(i => i.InvoiceNumber, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => new
                {
                    First = g.First(),
                    TotalAmount = decimal.Round(g.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero)
                },
                StringComparer.OrdinalIgnoreCase);

        var settlementByInvoice = settlements
            .GroupBy(s => s.InvoiceNumber, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => decimal.Round(g.Sum(x => x.Amount), 2, MidpointRounding.AwayFromZero),
                StringComparer.OrdinalIgnoreCase);

        var allKeys = new HashSet<string>(invoiceByNumber.Keys, StringComparer.OrdinalIgnoreCase);
        allKeys.UnionWith(settlementByInvoice.Keys);

        var results = new List<ReconciliationRecord>(allKeys.Count);
        var now = DateTime.UtcNow;

        foreach (var invoiceNumber in allKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var hasInvoice = invoiceByNumber.TryGetValue(invoiceNumber, out var inv);
            var hasSettlement = settlementByInvoice.TryGetValue(invoiceNumber, out var settledAmount);

            var erpAmount = hasInvoice ? inv!.TotalAmount : 0m;
            var actualSettled = hasSettlement ? settledAmount : 0m;
            var variance = decimal.Round(actualSettled - erpAmount, 2, MidpointRounding.AwayFromZero);

            ReconciliationStatus status;
            string diagnosis;

            if (hasInvoice && !hasSettlement)
            {
                status = ReconciliationStatus.MissingInPayment;
                diagnosis = $"ERP invoice {invoiceNumber} (${erpAmount:N2}) has no matching gateway settlement.";
            }
            else if (!hasInvoice && hasSettlement)
            {
                status = ReconciliationStatus.MissingInErp;
                diagnosis = $"Orphan payment settlement (${actualSettled:N2}) references unknown ERP invoice {invoiceNumber}.";
            }
            else if (variance != 0m)
            {
                status = ReconciliationStatus.AmountMismatch;
                var direction = variance < 0 ? "short-paid" : "over-paid";
                diagnosis = $"Invoice {invoiceNumber} {direction} by ${Math.Abs(variance):N2} (ERP ${erpAmount:N2} vs Settled ${actualSettled:N2}).";
            }
            else
            {
                status = ReconciliationStatus.Matched;
                diagnosis = "Exact penny-level match between ERP and payment settlement.";
            }

            // Preserve manual resolution if discrepancy was already audibly resolved and amounts did not change.
            if (existingRecords is not null
                && existingRecords.TryGetValue(invoiceNumber, out var prev)
                && prev.Status == ReconciliationStatus.ResolvedManually
                && prev.ErpAmount == erpAmount
                && prev.SettledAmount == actualSettled)
            {
                results.Add(prev);
                continue;
            }

            results.Add(new ReconciliationRecord
            {
                InvoiceNumber = invoiceNumber,
                JobCode = hasInvoice ? inv!.First.JobCode : "UNKNOWN",
                CustomerName = hasInvoice ? inv!.First.CustomerName : "Unattributed Settlement",
                ErpAmount = erpAmount,
                SettledAmount = actualSettled,
                Variance = variance,
                Status = status,
                Diagnosis = diagnosis,
                UpdatedAtUtc = now
            });
        }

        return results;
    }

    public static bool VerifyDoubleEntryBalance(IEnumerable<LedgerEntry> entries)
    {
        // Every double-entry posting debits one account and credits another for the exact same positive amount.
        decimal totalDebits = 0m;
        decimal totalCredits = 0m;

        foreach (var entry in entries)
        {
            if (entry.Amount <= 0m || string.IsNullOrWhiteSpace(entry.DebitAccount) || string.IsNullOrWhiteSpace(entry.CreditAccount))
                return false;

            totalDebits += entry.Amount;
            totalCredits += entry.Amount;
        }

        return totalDebits == totalCredits;
    }
}
