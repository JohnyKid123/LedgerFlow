# LedgerFlow

Event-sourced double-entry ledger and audit engine in .NET 10 / C#. LedgerFlow records every account lifecycle change and journal posting as an immutable event, enforces debit-credit invariants in integer minor units, and rebuilds balances at any version or timestamp.

[![CI](https://github.com/JohnyKid123/LedgerFlow/actions/workflows/ci.yml/badge.svg)](https://github.com/JohnyKid123/LedgerFlow/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

## Architecture

```mermaid
flowchart LR
    Client[API Client] --> Command[Command API]
    Command --> Validator[Invariant Validator]
    Validator --> Store[Append-Only Event Store]
    Store --> Snapshots[Snapshot Store]
    Store --> Projections[Read Projections]
    Snapshots --> Replay[Point-in-Time Replay]
    Projections --> Trial[Trial Balance]
    Store --> Audit[Account Audit Stream]
    Replay --> Trial
```

Commands enter through ASP.NET Core Minimal APIs. The domain validator checks double-entry rules before any write: at least two legs, `Sum(Debits) == Sum(Credits)`, a single ISO 4217 currency, matching account currencies, frozen-account guards, and the optional overdraft policy. Accepted commands append events to streams keyed by account or journal id. Each `(StreamId, Version)` pair is unique, which is the optimistic concurrency check (`ExpectedVersion`). Snapshots shorten replay; projections serve current account and journal reads. Trial balance and `GET /api/accounts/{id}/events` are derived from that same history.

## Design trade-offs

**Integer minor units.** `Money` stores a `long` amount plus an ISO 4217 code. Arithmetic never uses `float`, `double`, or `decimal` rounding. Display helpers format major units from the currency exponent (JPY = 0, USD = 2, BHD = 3).

**Optimistic concurrency.** Writers supply optional `expectedVersions` per account. A mismatch, or a unique-index collision on `(StreamId, Version)`, returns `409 Conflict`. Concurrent conflicting posts therefore leave the ledger with exactly one winner and an unchanged invariant `TotalDebits == TotalCredits`.

**Immutable reversals.** A reversal never edits or deletes the original entry. It posts a compensating journal with debit and credit swapped, links `reversalOf` / `reversedBy`, and restores the net balance to the pre-posting position. Reversing twice, or reversing a reversal, is rejected.

**SQLite by default, PostgreSQL optional.** Tests and local runs use SQLite with no external services. Docker Compose switches the same EF Core model to PostgreSQL through the connection string.

## Solution layout

| Project | Role |
| --- | --- |
| `src/LedgerFlow.Core` | Aggregates, events, `Money`, invariants, snapshot/replay |
| `src/LedgerFlow.Infrastructure` | EF Core event store, idempotency, snapshots, projections |
| `src/LedgerFlow.Api` | Minimal APIs, ProblemDetails, OpenAPI, `/health`, `/metrics` |
| `tests/LedgerFlow.UnitTests` | Domain, replay, snapshot, and reversal tests |
| `tests/LedgerFlow.IntegrationTests` | `WebApplicationFactory<Program>` HTTP tests |

## Quickstart

Requires the .NET 10 SDK.

```bash
dotnet restore LedgerFlow.sln
dotnet build LedgerFlow.sln
dotnet run --project src/LedgerFlow.Api
```

The API listens on `http://localhost:5080`. Swagger UI is at `http://localhost:5080/swagger`.

```bash
# Open accounts
CASH=$(curl -s -X POST http://localhost:5080/api/accounts \
  -H 'Content-Type: application/json' \
  -d '{"name":"Cash","currency":"USD","type":"Asset","allowOverdraft":false}' | jq -r .id)

REVENUE=$(curl -s -X POST http://localhost:5080/api/accounts \
  -H 'Content-Type: application/json' \
  -d '{"name":"Revenue","currency":"USD","type":"Revenue","allowOverdraft":true}' | jq -r .id)

# Post a balanced journal entry
curl -s -X POST http://localhost:5080/api/entries \
  -H 'Content-Type: application/json' \
  -H "Idempotency-Key: invoice-1001" \
  -d "{\"description\":\"Invoice 1001\",\"legs\":[{\"accountId\":\"$CASH\",\"side\":\"Debit\",\"amountMinor\":12500,\"currency\":\"USD\"},{\"accountId\":\"$REVENUE\",\"side\":\"Credit\",\"amountMinor\":12500,\"currency\":\"USD\"}]}"

# Point-in-time balance and trial balance
curl -s "http://localhost:5080/api/accounts/$CASH?atVersion=1"
curl -s http://localhost:5080/api/ledger/trial-balance
curl -s http://localhost:5080/health
curl -s 'http://localhost:5080/metrics?format=prometheus'
```

### Docker Compose (API + PostgreSQL)

```bash
docker compose up --build
```

The API is published on `http://localhost:8080` and stores events in PostgreSQL.

## API

| Method | Path | Description |
| --- | --- | --- |
| `POST` | `/api/accounts` | Open an account |
| `GET` | `/api/accounts` | List current account projections |
| `GET` | `/api/accounts/{id}` | Current balance; `?atVersion=` or `?asOf=` replays history |
| `POST` | `/api/accounts/{id}/freeze` | Freeze an account |
| `POST` | `/api/accounts/{id}/unfreeze` | Unfreeze an account |
| `GET` | `/api/accounts/{id}/events` | Append-only audit stream |
| `POST` | `/api/entries` | Post a journal entry (`Idempotency-Key` required; optional `expectedVersions`) |
| `GET` | `/api/entries/{id}` | Journal entry and legs |
| `POST` | `/api/entries/{id}/reverse` | Immutable compensating reversal |
| `GET` | `/api/ledger/trial-balance` | Per-currency trial balance (`TotalDebits == TotalCredits`) |
| `GET` | `/health` | Liveness and database connectivity |
| `GET` | `/metrics` | JSON metrics; Prometheus text via `Accept: text/plain` or `?format=prometheus` |

Errors use RFC 7807 `ProblemDetails`. Optimistic concurrency and frozen-account violations return `409 Conflict`. Unbalanced entries and currency mismatches return `422 Unprocessable Entity`.

## Tests

```bash
dotnet test LedgerFlow.sln
```

Unit tests cover `Money`, multi-currency validation, double-entry invariants, freeze/unfreeze, replay, snapshots, and reversals. Integration tests cover the HTTP lifecycle, idempotent posting, optimistic concurrency, point-in-time balances, reversals, trial balance, `/health`, and `/metrics`. The suite uses SQLite and does not require Docker.

## License

MIT. See [LICENSE](LICENSE).
