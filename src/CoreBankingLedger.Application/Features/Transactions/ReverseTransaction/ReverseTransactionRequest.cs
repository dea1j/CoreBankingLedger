using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace CoreBankingLedger.API.Contracts.Transactions;

public sealed record ReverseTransactionRequest(
    string Reference,
    string? Description = null);
