# ADR 002: Deterministic Reconciliation & Penny-Exact Arithmetic

## Status
Accepted

## Context
Comparing ERP job-cost invoices against payment gateway settlements often fails in production due to floating-point rounding drift, out-of-order webhook delivery, and unrecorded gateway fees. Coupling reconciliation rules directly to database queries makes edge cases slow and brittle to test.

## Decision
1. Isolate reconciliation logic in a **pure, zero-I/O `ReconciliationEngine`** inside `LedgerPulse.Core`.
2. Enforce `decimal(18,2)` precision across EF Core configurations and `MidpointRounding.AwayFromZero` for all variance calculations.
3. Classify every invoice deterministically into `Matched`, `AmountMismatch`, `MissingInPayment`, `MissingInErp`, or `ResolvedManually`.
4. Require manual discrepancy resolutions to post an **auditable adjusting double-entry `LedgerEntry`** rather than mutating historical invoices.

## Consequences
- Every edge case (short-pays, over-pays, orphan payouts, out-of-order arrivals) is verified in milliseconds via pure xUnit tests.
- Historical ledger entries remain append-only and audit-ready.
