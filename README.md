# CoreBankingLedger

[![.NET 8.0](https://img.shields.io/badge/.NET-8.0-blue.svg)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Clean Architecture](https://img.shields.io/badge/Architecture-Clean%20%2F%20DDD-emerald.svg)](https://blog.cleancoder.com/uncle-bob/2012/08/13/the-clean-architecture.html)
[![PostgreSQL](https://img.shields.io/badge/Database-PostgreSQL-336791.svg)](https://www.postgresql.org/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A robust, enterprise-grade **Core Banking Ledger** system built with **.NET 8**, **C#**, and **Entity Framework Core**. Designed using **Domain-Driven Design (DDD)** and **Clean Architecture**, this ledger guarantees immutable transaction tracking, strict balance invariants, multi-currency support, and race-condition prevention via optimistic concurrency control.

---

## Table of Contents

- [Core Principles & Design](#core-principles--design)
  - [Double-Entry Bookkeeping](#double-entry-bookkeeping)
  - [Balance Invariants & Overdraft Protection](#balance-invariants--overdraft-protection)
  - [Optimistic Concurrency Control](#optimistic-concurrency-control)
  - [Auditability & Immutability](#auditability--immutability)
- [Domain Model Specification](#domain-model-specification)
  - [Entities](#entities)
  - [Domain Exceptions](#domain-exceptions)
- [Technology Stack](#technology-stack)
- [Getting Started](#getting-started)
  - [Prerequisites](#prerequisites)
  - [Clone & Build](#clone--build)
  - [Running Tests](#running-tests)
- [Database Configuration & EF Core Migrations](#database-configuration--ef-core-migrations)
- [License](#license)

---

## Core Principles & Design

Financial ledger systems demand absolute data integrity, consistency, and traceability. `CoreBankingLedger` is built around the following foundational principles:

### Double-Entry Bookkeeping

Money cannot appear or disappear. Every movement of funds is represented as a `Transaction` containing balanced `LedgerEntry` records:

- **Debit (-)** reduces an account's balance or transfers funds out.
- **Credit (+)** increases an account's balance or transfers funds in.
- For transfers, the sum of debits and credits across involved accounts must net to zero.

```
                  ┌───────────────────────────────┐
                  │          Transaction          │
                  │ (Type: Transfer, Amount: 100) │
                  └──────────────┬────────────────┘
                                 │
                 ┌───────────────┴───────────────┐
                 ▼                               ▼
    ┌─────────────────────────┐     ┌─────────────────────────┐
    │       LedgerEntry       │     │       LedgerEntry       │
    │  Amount: -100 (Debit)   │     │  Amount: +100 (Credit)  │
    │   Account: Sender Acct  │     │  Account: Receiver Acct │
    └─────────────────────────┘     └─────────────────────────┘
```

### Balance Invariants & Overdraft Protection

- Account balances can never drop below zero unless explicitly designed with credit limits.
- The `Account.Debit(amount)` method strictly enforces `CurrentBalance >= amount` and throws an `InsufficientFundsException` if violated.
- Closed or inactive accounts cannot accept credits or debits.
- An account cannot be deactivated if it has a non-zero balance.

### Optimistic Concurrency Control

In high-throughput financial environments, simultaneous debits or transfers against the same account could result in double-spending or race conditions.

- The `Account` aggregate root features a `RowVersion` (`byte[]`) concurrency token.
- Any concurrent modification during persistence triggers a concurrency violation, allowing the application to safely roll back or retry without corrupting balances.

### Auditability & Immutability

- Once written, `LedgerEntry` records are append-only and immutable.
- Every ledger entry captures a snapshot of `BalanceAfter` and an incremental `SequenceNumber` for point-in-time balance reconstruction and audit reconciliation.
- Every `Transaction` requires a unique `Reference` to guarantee idempotency across payment gateways and external clients.

---

## Domain Model Specification

### Entities

| Entity            | Description                                            | Key Properties & Behaviors                                                                                                                                                                                                    |
| :---------------- | :----------------------------------------------------- | :---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **`Account`**     | Aggregate root representing a customer's bank account. | `UserId`, `AccountNumber`, `Currency`, `CurrentBalance`, `RowVersion`, `IsActive`.<br/>Methods: `Credit()`, `Debit()`, `Activate()`, `Deactivate()`.                                                                          |
| **`Transaction`** | Financial transaction event coordinating ledger legs.  | `Reference`, `Type`, `Amount`, `Currency`, `Description`, `Metadata`, `ProcessedAtUtc`.<br/>Factory methods: `CreateDeposit()`, `CreateWithdrawal()`, `CreateTransfer()`.<br/>Methods: `AddDebitEntry()`, `AddCreditEntry()`. |
| **`LedgerEntry`** | Single entry line item associated with a transaction.  | `TransactionId`, `AccountId`, `Amount` (signed decimal), `BalanceAfter`, `SequenceNumber`.                                                                                                                                    |
| **`BaseEntity`**  | Base class for all domain entities.                    | `Id` (`Guid`), `CreatedAtUtc` (`DateTime`), `UpdatedAtUtc` (`DateTime?`), `MarkAsModified()`.                                                                                                                                 |

### Domain Exceptions

- **`InsufficientFundsException`**: Raised when attempting to debit an amount exceeding the account's available balance.
- **`ConcurrencyException`**: Raised when an optimistic lock conflict is detected on an entity.

---

## Technology Stack

- **Runtime & Language**: [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), C# 12
- **Persistence / ORM**: [Entity Framework Core 8.0](https://learn.microsoft.com/en-us/ef/core/) with [Npgsql PostgreSQL](https://www.npgsql.org/efcore/)
- **API Documentation**: [Swagger / OpenAPI (Swashbuckle)](https://github.com/domaindrivendev/Swashbuckle.AspNetCore)
- **Testing Frameworks**: [xUnit](https://xunit.net/), [FluentAssertions](https://fluentassertions.com/), [Moq](https://github.com/moq/moq4)
- **Integration Test Harness**: [Testcontainers for .NET](https://dotnet.testcontainers.org/) (PostgreSQL Docker container)

---

## Getting Started

### Prerequisites

- [.NET 8.0 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) or higher
- [PostgreSQL 14+](https://www.postgresql.org/download/) or [Docker Desktop](https://www.docker.com/products/docker-desktop/) (for local containerized database)
- An IDE such as Visual Studio 2022, JetBrains Rider, or VS Code with C# Dev Kit

### Clone & Build

1. **Clone the repository:**

   ```bash
   git clone https://github.com/your-username/CoreBankingLedger.git
   cd CoreBankingLedger
   ```

2. **Restore dependencies:**

   ```bash
   dotnet restore
   ```

3. **Build the solution:**
   ```bash
   dotnet build
   ```

### Running Tests

Execute all unit and integration test suites:

```bash
dotnet test
```

To run tests with code coverage:

```bash
dotnet test --collect:"XPlat Code Coverage"
```

---

## Database Configuration & EF Core Migrations

### Configuring the Connection String

Configure your PostgreSQL connection string in `src/CoreBankingLedger.API/appsettings.json` (or `appsettings.Development.json`):

```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=CoreBankingLedgerDb;Username=postgres;Password=your_password"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "*"
}
```

---

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.
