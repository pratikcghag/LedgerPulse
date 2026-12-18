# ADR 003: Payload-Hashed Idempotency Keys & Optimistic Concurrency

## Status
Accepted

## Context
Payment gateways and ERP batch jobs routinely retry webhooks during network timeouts. A naive duplicate check on `InvoiceNumber` can silently drop legitimate partial settlements, while trusting an `Idempotency-Key` without payload verification allows accidental reuse of keys with mutated amounts.

## Decision
1. Store every processed `Idempotency-Key` alongside the **SHA-256 hash of the canonical request payload** in the same transaction as the domain write.
   - Same key + same payload hash → return `200 OK` (`DuplicateBlocked`) without re-posting ledger lines.
   - Same key + different payload hash → return `409 Conflict` (`IdempotencyConflict`).
2. Protect `OutboxMessage` state transitions with an EF Core concurrency token (`ConcurrencyVersion`) to prevent double-dispatch across horizontally scaled worker instances.

## Consequences
- Safe webhook retries under heavy network chaos.
- Immediate detection of buggy client integrations reusing idempotency keys across distinct payloads.
