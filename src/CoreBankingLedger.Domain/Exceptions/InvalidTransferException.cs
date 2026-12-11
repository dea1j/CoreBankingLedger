namespace CoreBankingLedger.Domain.Exceptions;

public class InvalidTransferException : Exception
{
    public InvalidTransferException(string message)
        : base(message)
    {
    }

    public InvalidTransferException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
