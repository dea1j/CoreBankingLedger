using CoreBankingLedger.Domain.Enums;

namespace CoreBankingLedger.Application.Common.Interfaces;

public interface IAccountNumberGenerator
{
    string Generate(Currency currency);
}
