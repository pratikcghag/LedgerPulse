using LedgerPulse.Core.Domain;

namespace LedgerPulse.Core.Services;

public sealed record ChaosCommand(
    string IdempotencyKey,
    ErpInvoice? Invoice,
    PaymentSettlement? Settlement,
    bool SimulateTransientFailure = false,
    bool SimulatePermanentFailure = false);

/// <summary>
/// Generates deterministic, realistic enterprise chaos bursts:
/// - Clean matched ERP + Payment pairs
/// - Duplicate webhook retries (same Idempotency-Key)
/// - Out-of-order deliveries (settlement arrives before ERP invoice)
/// - Penny & fee-deduction amount mismatches
/// - Missing settlements & orphan gateway payouts
/// - Transient & permanent outbox dispatch faults
/// </summary>
public sealed class ChaosEventGenerator
{
    private static readonly string[] Customers =
    [
        "Apex Aerospace Fab",
        "Meridian Marine Fleet",
        "Vanguard Industrial MRO",
        "Ironworks Precision Co",
        "NorthStar Defense Systems",
        "Pacific Heavy Machinery"
    ];

    private static readonly string[] Gateways = ["Stripe", "ACH-Direct", "WireTransfer"];

    public IReadOnlyList<ChaosCommand> GenerateBurst(int invoiceCount = 40, int seed = 42, int batchPrefix = 1)
    {
        var rng = new Random(seed);
        var commands = new List<ChaosCommand>(invoiceCount * 3);

        for (var i = 1; i <= invoiceCount; i++)
        {
            var invNumber = $"INV-{batchPrefix:D2}-{i:D4}";
            var jobCode = $"JOB-{2026}-{(i % 12) + 1:D3}";
            var customer = Customers[rng.Next(Customers.Length)];
            var amount = decimal.Round((decimal)(rng.Next(125000, 1850000)) / 100m, 2);
            var gateway = Gateways[rng.Next(Gateways.Length)];

            var invoice = new ErpInvoice
            {
                InvoiceNumber = invNumber,
                JobCode = jobCode,
                CustomerName = customer,
                Amount = amount,
                IssuedAtUtc = DateTime.UtcNow.AddMinutes(-rng.Next(1, 240))
            };

            var invKey = $"erp:{invNumber}";
            var roll = rng.Next(100);

            if (roll < 62)
            {
                // Happy path + occasional duplicate webhook retry
                commands.Add(new ChaosCommand(invKey, invoice, null, SimulateTransientFailure: roll < 8));
                var settlement = MakeSettlement(invNumber, gateway, amount, i, batchPrefix);
                var payKey = $"pay:{invNumber}";
                commands.Add(new ChaosCommand(payKey, null, settlement));

                if (roll < 22)
                {
                    // Duplicate retry with identical idempotency key — must be blocked
                    commands.Add(new ChaosCommand(payKey, null, settlement));
                }
            }
            else if (roll < 74)
            {
                // Out-of-order: settlement arrives BEFORE ERP invoice
                var settlement = MakeSettlement(invNumber, gateway, amount, i, batchPrefix);
                commands.Add(new ChaosCommand($"pay:{invNumber}", null, settlement));
                commands.Add(new ChaosCommand(invKey, invoice, null));
            }
            else if (roll < 86)
            {
                // Amount mismatch (e.g., unrecorded 2.9% gateway fee or wire deduction)
                var feeDelta = decimal.Round(amount * 0.029m + 0.30m, 2, MidpointRounding.AwayFromZero);
                var shortAmount = Math.Max(1m, amount - feeDelta);
                commands.Add(new ChaosCommand(invKey, invoice, null));
                commands.Add(new ChaosCommand($"pay:{invNumber}", null, MakeSettlement(invNumber, gateway, shortAmount, i, batchPrefix)));
            }
            else if (roll < 94)
            {
                // Missing in payment (ERP issued, gateway never settled) + duplicate ERP retry
                commands.Add(new ChaosCommand(invKey, invoice, null, SimulatePermanentFailure: roll >= 91));
                commands.Add(new ChaosCommand(invKey, invoice, null));
            }
            else
            {
                // Orphan payment settlement (missing in ERP)
                var orphanInv = $"INV-{batchPrefix:D2}-ORPHAN-{i:D3}";
                commands.Add(new ChaosCommand($"pay:{orphanInv}", null, MakeSettlement(orphanInv, gateway, amount, i, batchPrefix)));
            }
        }

        return commands;
    }

    private static PaymentSettlement MakeSettlement(string invNumber, string gateway, decimal amount, int index, int batch) =>
        new()
        {
            ExternalTransactionId = $"TXN-{batch:D2}-{index:D5}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            InvoiceNumber = invNumber,
            Gateway = gateway,
            Amount = amount,
            SettledAtUtc = DateTime.UtcNow
        };
}
