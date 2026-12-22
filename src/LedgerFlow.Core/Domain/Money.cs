using System.Globalization;

namespace LedgerFlow.Core.Domain;

/// <summary>
/// Immutable monetary amount in integer minor units. Floating-point types are never used.
/// </summary>
public readonly record struct Money : IComparable<Money>
{
    public Money(long amountMinor, string currency)
    {
        AmountMinor = amountMinor;
        Currency = CurrencyCatalog.Normalize(currency);
    }

    public long AmountMinor { get; }

    public string Currency { get; }

    public bool IsZero => AmountMinor == 0;

    public bool IsPositive => AmountMinor > 0;

    public bool IsNegative => AmountMinor < 0;

    public static Money Zero(string currency) => new(0, currency);

    public static Money FromMinor(long amountMinor, string currency) => new(amountMinor, currency);

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(checked(AmountMinor + other.AmountMinor), Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        return new Money(checked(AmountMinor - other.AmountMinor), Currency);
    }

    public Money Negate() => new(checked(-AmountMinor), Currency);

    public Money Abs() => AmountMinor < 0 ? Negate() : this;

    public static Money operator +(Money left, Money right) => left.Add(right);

    public static Money operator -(Money left, Money right) => left.Subtract(right);

    public static Money operator -(Money value) => value.Negate();

    public int CompareTo(Money other)
    {
        EnsureSameCurrency(other);
        return AmountMinor.CompareTo(other.AmountMinor);
    }

    public static bool operator <(Money left, Money right) => left.CompareTo(right) < 0;

    public static bool operator >(Money left, Money right) => left.CompareTo(right) > 0;

    public static bool operator <=(Money left, Money right) => left.CompareTo(right) <= 0;

    public static bool operator >=(Money left, Money right) => left.CompareTo(right) >= 0;

    public string ToMajorString()
    {
        var exponent = CurrencyCatalog.GetMinorUnitExponent(Currency);
        if (exponent == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{AmountMinor} {Currency}");
        }

        var scale = Pow10(exponent);
        var sign = AmountMinor < 0 ? "-" : string.Empty;
        var absolute = Math.Abs(AmountMinor);
        var major = absolute / scale;
        var minor = absolute % scale;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{sign}{major}.{minor.ToString($"D{exponent}", CultureInfo.InvariantCulture)} {Currency}");
    }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{AmountMinor} {Currency} minor");

    private void EnsureSameCurrency(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
        {
            throw new LedgerValidationException(
                LedgerErrorCodes.CurrencyMismatch,
                $"Cannot operate on mixed currencies {Currency} and {other.Currency}.");
        }
    }

    private static long Pow10(int exponent)
    {
        long value = 1;
        for (var i = 0; i < exponent; i++)
        {
            value *= 10;
        }

        return value;
    }
}
