# ADR 001: Transactional Outbox Over Dual Writes

## Status
Accepted

## Context
Financial ingestion endpoints must persist domain state (ERP invoices, payment settlements, double-entry ledger lines) and publish integration events to downstream systems (billing, ERP webhooks, analytics). Writing to SQL Server and publishing to a message broker in two separate operations creates a classic **dual-write failure window**: if the process crashes after committing to SQL but before publishing, downstream consumers silently drift out of sync.

## Decision
Persist an `OutboxMessage` row inside the **exact same ACID database transaction** as the domain entity and double-entry `LedgerEntry`. A dedicated background worker (`OutboxBackgroundWorker` + `OutboxDispatcher`) polls pending messages, increments an optimistic `ConcurrencyVersion` token, applies exponential backoff on transient failures, and moves poisoned messages to a **Dead-Letter Queue (DLQ)** after `MaxAttempts` with manual replay support.

## Consequences
- **Guarantees:** At-least-once event delivery with zero lost events on process crashes.
- **Trade-off:** Downstream consumers must be idempotent (mitigated by `CorrelationId` + `IdempotencyKey`).
- **Operational Visibility:** Stuck or poisoned messages are immediately visible and replayable from the Blazor Command Center.
