namespace CoreBankingLedger.Domain.Exceptions;

public class DuplicateResourceException : Exception
{
    public string? ConstraintName { get; }

    public DuplicateResourceException(string message, string? constraintName = null, Exception? innerException = null)
        : base(message, innerException)
    {
        ConstraintName = constraintName;
    }
}
