# LedgerPulse

[![CI](https://github.com/pratikcghag/LedgerPulse/actions/workflows/ci.yml/badge.svg)](https://github.com/pratikcghag/LedgerPulse/actions/workflows/ci.yml)
[![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e.svg)](LICENSE)

**A reference implementation of invoice and payment reconciliation with a transactional outbox**, built with .NET 9, Blazor Server, EF Core (SQL Server or SQLite), OpenTelemetry and Terraform.

It shows how to post each event once, match invoices to settlements to the exact cent, and recover from duplicate, late and failing messages. A built-in generator creates those conditions so you can watch what happens.

> **What is simulated:** the ERP, the payment gateways and the message broker. The outbox stores, retries, dead-letters and replays messages, but it does not send them anywhere. To use it for real, replace the simulated delivery in [`OutboxDispatcher`](src/LedgerPulse.Infrastructure/Services/OutboxProcessorService.cs) with a call to your broker.

![LedgerPulse Command Center](docs/screenshots/dashboard.png)

---

## Architecture

```mermaid
flowchart LR
    ERP["ERP Invoices / Job Costing"] --> API["Minimal API / Chaos Engine"]
    GW["Payment Gateway Webhooks"] --> API
    API --> IDEM{"Idempotency Guard\n(Key + SHA-256 Hash)"}
    IDEM -- "Duplicate" --> BLK["200 OK · Blocked Safely"]
    IDEM -- "Payload Mutated" --> CONF["409 Conflict"]
    IDEM -- "New Event" --> TX["Single ACID Transaction"]
    TX --> DB[("SQL Server / SQLite\nInvoices · Settlements\nDouble-Entry Ledger\nOutboxMessages")]
    DB --> WORKER["Outbox Background Worker\n(Optimistic Concurrency + Backoff)"]
    WORKER -- "Max Retries Exceeded" --> DLQ["Dead-Letter Queue\n(One-Click Replay)"]
    DB --> RECON["Deterministic Reconciliation Engine\n(Zero-I/O · Decimal(18,2))"]
    RECON --> UI["Blazor Command Center\n+ OpenTelemetry Metrics"]
```

---

## How It Works

| Goal | Implementation |
| :--- | :--- |
| **No dual writes** | Domain entity, double-entry `LedgerEntry`, `IdempotencyRecord`, and `OutboxMessage` commit inside a single ACID transaction ([ADR 001](docs/adr/001-transactional-outbox.md)). |
| **Payload-Verified Idempotency** | Replayed `Idempotency-Key` headers with identical SHA-256 payload hashes return `200 OK` without double-posting; mutated payloads on a reused key return `409 Conflict` ([ADR 003](docs/adr/003-idempotency-and-concurrency.md)). |
| **Penny-Exact Reconciliation** | Pure, zero-I/O `ReconciliationEngine` using `decimal(18,2)` classifies `Matched`, `AmountMismatch`, `MissingInPayment`, and `MissingInErp` deterministically ([ADR 002](docs/adr/002-deterministic-reconciliation.md)). |
| **Auditable Discrepancy Resolution** | Resolving an open variance posts an append-only adjusting double-entry journal entry rather than mutating historical invoices. |
| **Outbox retries and dead letters** | Optimistic concurrency (`ConcurrencyVersion`), exponential backoff on transient faults, automatic Dead-Letter Queue transition, and manual DLQ replay. |
| **Observability & Cloud IaC** | OpenTelemetry `ActivitySource` & `Meter` instrumentation, `/health` probe, Docker Compose with SQL Server 2022, and Terraform Azure IaC with zero-downtime staging slots. |

---

## Quickstart

### 1. Run Locally
Needs only the .NET SDK. Uses SQLite by default and seeds an initial deterministic chaos burst on first startup:

```bash
dotnet run --project src/LedgerPulse.Web
```

Open the Blazor Command Center, click **Run Chaos Burst (+35 Invoices)**, inspect flagged variances, post adjusting journal resolutions, and replay Dead-Letter Queue messages.

### 2. Run Full Stack with SQL Server 2022 (Docker Compose)

```bash
docker compose up --build
```

### 3. Run the xUnit Test Suite

```bash
dotnet test --configuration Release
```

Tests verify ACID ingestion, duplicate & mutated-payload idempotency, transient outbox retries, DLQ transition & replay, penny-exact variance classification, and end-to-end chaos runs.

---

## REST API Endpoints

| Method | Endpoint | Description |
| :--- | :--- | :--- |
| `POST` | `/api/ingest/invoice` | Ingest ERP invoice (requires `Idempotency-Key` header) |
| `POST` | `/api/ingest/settlement` | Ingest payment settlement (requires `Idempotency-Key` header) |
| `POST` | `/api/chaos/run?invoices=35` | Trigger a seeded chaos burst & return metrics report |
| `GET` | `/api/summary` | Real-time ledger balance, parity %, and outbox stats |
| `GET` | `/api/reconciliation` | Full reconciliation queue sorted by variance |
| `GET` | `/health` | Readiness / liveness health probe |

---

## Architecture Decision Records & Infrastructure

- [ADR 001: Transactional Outbox Over Dual Writes](docs/adr/001-transactional-outbox.md)
- [ADR 002: Deterministic Reconciliation & Penny-Exact Arithmetic](docs/adr/002-deterministic-reconciliation.md)
- [ADR 003: Payload-Hashed Idempotency Keys & Optimistic Concurrency](docs/adr/003-idempotency-and-concurrency.md)
- [Azure Terraform IaC](infra/terraform/main.tf): provisions Linux App Service (.NET 9) with a `staging` slot, Azure SQL Server & Database, Application Insights, and Log Analytics Workspace (validated in GitHub Actions CI).

---

## Author

Built by **[Pratik C. Ghag](https://www.linkedin.com/in/pratik-ghag/)**, Technical Lead · Enterprise .NET, Blazor, SQL Server & Azure.
