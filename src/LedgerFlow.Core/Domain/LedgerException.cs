namespace LedgerFlow.Core.Domain;

public enum LedgerErrorKind
{
    BadRequest,
    NotFound,
    Conflict,
    Validation
}

public class LedgerException : Exception
{
    public LedgerException(string code, string message, LedgerErrorKind kind)
        : base(message)
    {
        Code = code;
        Kind = kind;
    }

    public string Code { get; }

    public LedgerErrorKind Kind { get; }
}

public sealed class LedgerNotFoundException : LedgerException
{
    public LedgerNotFoundException(string code, string message)
        : base(code, message, LedgerErrorKind.NotFound)
    {
    }
}

public sealed class LedgerConflictException : LedgerException
{
    public LedgerConflictException(string code, string message)
        : base(code, message, LedgerErrorKind.Conflict)
    {
    }
}

public sealed class LedgerValidationException : LedgerException
{
    public LedgerValidationException(string code, string message)
        : base(code, message, LedgerErrorKind.Validation)
    {
    }
}

public sealed class LedgerBadRequestException : LedgerException
{
    public LedgerBadRequestException(string code, string message)
        : base(code, message, LedgerErrorKind.BadRequest)
    {
    }
}

public static class LedgerErrorCodes
{
    public const string AccountNotFound = "account_not_found";
    public const string EntryNotFound = "entry_not_found";
    public const string AccountFrozen = "account_frozen";
    public const string AccountAlreadyFrozen = "account_already_frozen";
    public const string AccountNotFrozen = "account_not_frozen";
    public const string ConcurrencyConflict = "concurrency_conflict";
    public const string IdempotencyConflict = "idempotency_conflict";
    public const string EntryAlreadyReversed = "entry_already_reversed";
    public const string CannotReverseReversal = "cannot_reverse_reversal";
    public const string UnbalancedEntry = "unbalanced_entry";
    public const string CurrencyMismatch = "currency_mismatch";
    public const string CrossCurrencyEntry = "cross_currency_entry";
    public const string InvalidLegs = "invalid_legs";
    public const string InvalidAmount = "invalid_amount";
    public const string InvalidCurrency = "invalid_currency";
    public const string InsufficientFunds = "insufficient_funds";
    public const string InvalidAccountName = "invalid_account_name";
    public const string DuplicateAccountLeg = "duplicate_account_leg";
    public const string MissingIdempotencyKey = "missing_idempotency_key";
    public const string InvalidPointInTime = "invalid_point_in_time";
}
