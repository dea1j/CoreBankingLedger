namespace CoreBankingLedger.Domain.Exceptions;

public class UnbalancedTransactionException : Exception
{
    public Guid TransactionId { get; }
    public decimal NetAmount { get; }
    public int EntryCount { get; }

    public UnbalancedTransactionException(Guid transactionId, decimal netAmount, int entryCount)
        : base($"Transaction {transactionId} is unbalanced. Entry count: {entryCount}, net amount: {netAmount}.")
    {
        TransactionId = transactionId;
        NetAmount = netAmount;
        EntryCount = entryCount;
    }
}
