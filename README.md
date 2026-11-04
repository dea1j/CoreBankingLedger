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
- [Architecture & Solution Structure](#architecture--solution-structure)
- [Domain Model Specification](#domain-model-specification)
  - [Entities](#entities)
  - [Enums](#enums)
  - [Domain Exceptions](#domain-exceptions)
  - [Repository Interfaces](#repository-interfaces)
- [Technology Stack](#technology-stack)
- [Getting Started](#getting-started)
  - [Prerequisites](#prerequisites)
  - [Clone & Build](#clone--build)
  - [Running Tests](#running-tests)
- [Database Configuration & EF Core Migrations](#database-configuration--ef-core-migrations)
- [Roadmap & Implementation Plan](#roadmap--implementation-plan)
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

## Architecture & Solution Structure

The solution strictly enforces Clean Architecture (Hexagonal / Ports-and-Adapters) with dependencies pointing inward toward the pure domain core:

```
CoreBankingLedger.sln
│
├── src/
│   ├── CoreBankingLedger.Domain/             # Enterprise Business Rules & Entities
│   │   ├── Entities/
│   │   │   ├── Base/BaseEntity.cs            # Universal Id, CreatedAtUtc, UpdatedAtUtc
│   │   │   ├── Account.cs                    # Account aggregate with Credit/Debit methods
│   │   │   ├── Transaction.cs                # Transaction aggregate (Deposit, Withdrawal, Transfer)
│   │   │   └── LedgerEntry.cs                # Immutable double-entry ledger line item
│   │   ├── Enums/
│   │   │   ├── Currency.cs                   # ISO 4217 numeric currency codes
│   │   │   └── TransactionType.cs            # Deposit, Withdrawal, Transfer, Fee, Reversal
│   │   ├── Exceptions/
│   │   │   ├── InsufficientFundsException.cs # Thrown on invalid overdraft attempts
│   │   │   └── ConcurrencyException.cs       # Thrown when race condition is detected
│   │   └── Interfaces/
│   │       ├── IAccountRepository.cs         # Account retrieval & update contract
│   │       ├── ITransactionRepository.cs     # Transaction append & reference query
│   │       └── IUnitOfWork.cs                # Atomic transactional boundary (SaveChanges)
│   │
│   ├── CoreBankingLedger.Application/        # Application Business Rules & Orchestration
│   │   └── (Commands, Queries, DTOs, Handlers, Validators, Mappings)
│   │
│   ├── CoreBankingLedger.Infrastructure/     # Persistence & External Adapters
│   │   └── (EF Core DbContext, Entity Configurations, Npgsql PostgreSQL, Migrations)
│   │
│   └── CoreBankingLedger.API/                # Presentation / Entrypoint
│       ├── Program.cs                        # Web API configuration & dependency injection
│       ├── appsettings.json                  # Runtime configuration & connection strings
│       └── CoreBankingLedger.API.http        # HTTP endpoint test scratchpad
│
└── tests/
    ├── CoreBankingLedger.Domain.Tests/       # Unit tests for Domain logic & invariants
    ├── CoreBankingLedger.Application.Tests/  # Unit tests for CQRS use case handlers
    └── CoreBankingLedger.Integration.Tests/  # End-to-end tests using Testcontainers (PostgreSQL)
```

---

## Domain Model Specification

### Entities

| Entity | Description | Key Properties & Behaviors |
| :--- | :--- | :--- |
| **`Account`** | Aggregate root representing a customer's bank account. | `UserId`, `AccountNumber`, `Currency`, `CurrentBalance`, `RowVersion`, `IsActive`.<br/>Methods: `Credit()`, `Debit()`, `Activate()`, `Deactivate()`. |
| **`Transaction`** | Financial transaction event coordinating ledger legs. | `Reference`, `Type`, `Amount`, `Currency`, `Description`, `Metadata`, `ProcessedAtUtc`.<br/>Factory methods: `CreateDeposit()`, `CreateWithdrawal()`, `CreateTransfer()`.<br/>Methods: `AddDebitEntry()`, `AddCreditEntry()`. |
| **`LedgerEntry`** | Single entry line item associated with a transaction. | `TransactionId`, `AccountId`, `Amount` (signed decimal), `BalanceAfter`, `SequenceNumber`. |
| **`BaseEntity`** | Base class for all domain entities. | `Id` (`Guid`), `CreatedAtUtc` (`DateTime`), `UpdatedAtUtc` (`DateTime?`), `MarkAsModified()`. |

### Enums

#### `Currency` (ISO 4217 Numeric Codes)
- `USD = 840` (United States Dollar)
- `EUR = 978` (Euro)
- `GBP = 826` (British Pound Sterling)
- `NGN = 566` (Nigerian Naira)

#### `TransactionType`
- `Deposit = 1`
- `Withdrawal = 2`
- `Transfer = 3`
- `Fee = 4`
- `Reversal = 5`

### Domain Exceptions

- **`InsufficientFundsException`**: Raised when attempting to debit an amount exceeding the account's available balance.
- **`ConcurrencyException`**: Raised when an optimistic lock conflict is detected on an entity.

### Repository Interfaces

- **`IAccountRepository`**:
  - `Task<Account> GetByIdAsync(Guid id, CancellationToken cancellationToken)`
  - `Task<Account> GetByAccountNumberAsync(string accountNumber, CancellationToken cancellationToken)`
  - `void Update(Account account)`
- **`ITransactionRepository`**:
  - `void Add(Transaction transaction)`
  - `Task<Transaction?> GetByReferenceAsync(string reference, CancellationToken cancellationToken)`
- **`IUnitOfWork`**:
  - `Task<int> SaveChangesAsync(CancellationToken cancellationToken)`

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

### Managing Migrations via EF Core CLI

Ensure you have the EF Core CLI tool installed:
```bash
dotnet tool install --global dotnet-ef
```

1. **Generate a new migration:**
   ```bash
   dotnet ef migrations add InitialCreate \
     --project src/CoreBankingLedger.Infrastructure \
     --startup-project src/CoreBankingLedger.API
   ```

2. **Apply migrations to the database:**
   ```bash
   dotnet ef database update \
     --project src/CoreBankingLedger.Infrastructure \
     --startup-project src/CoreBankingLedger.API
   ```

---

## Roadmap & Implementation Plan

- [x] **Phase 1: Solution Scaffolding & Architecture**
  - [x] Set up Clean Architecture layers (.Domain, .Application, .Infrastructure, .API).
  - [x] Configure test suites (Domain, Application, Integration with Testcontainers).
- [x] **Phase 2: Domain Modeling**
  - [x] Implement `Account`, `Transaction`, `LedgerEntry`, and `BaseEntity`.
  - [x] Implement business invariants, balance checks, debit/credit logic.
  - [x] Define enums (`Currency`, `TransactionType`) and custom exceptions.
  - [x] Define repository interfaces (`IAccountRepository`, `ITransactionRepository`, `IUnitOfWork`).
- [ ] **Phase 3: Persistence & Infrastructure**
  - [ ] Implement `CoreBankingLedgerDbContext` with Fluent API mappings.
  - [ ] Configure concurrency token mapping (`xmin` or `byte[]` for PostgreSQL).
  - [ ] Implement repository and Unit of Work classes.
  - [ ] Add initial database migration.
- [ ] **Phase 4: Application Layer (Use Cases)**
  - [ ] Account creation command & handler.
  - [ ] Deposit & Withdrawal command handlers.
  - [ ] Inter-account transfer command handler with atomic double-entry processing.
  - [ ] Input validation using FluentValidation.
- [ ] **Phase 5: Presentation & API**
  - [ ] RESTful endpoints for Account operations and Transactions.
  - [ ] Global exception handling middleware (ProblemDetails RFC 7807).
  - [ ] Idempotency header validation (`Idempotency-Key`).
- [ ] **Phase 6: Testing & Verification**
  - [ ] Domain entity unit tests (boundary and invariant testing).
  - [ ] Application command handler unit tests.
  - [ ] High-concurrency integration tests using Testcontainers to verify race-condition resistance.

---

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.
