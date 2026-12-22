using LedgerFlow.Core.Domain;

namespace LedgerFlow.UnitTests;

public sealed class MoneyTests
{
    [Fact]
    public void Add_SameCurrency_SumsMinorUnits()
    {
        var left = new Money(1250, "USD");
        var right = new Money(250, "usd");

        var sum = left.Add(right);

        Assert.Equal(1500, sum.AmountMinor);
        Assert.Equal("USD", sum.Currency);
    }

    [Fact]
    public void Subtract_SameCurrency_UsesIntegerArithmetic()
    {
        var result = new Money(1000, "EUR") - new Money(1, "EUR");
        Assert.Equal(999, result.AmountMinor);
    }

    [Fact]
    public void Add_MixedCurrencies_Throws()
    {
        var ex = Assert.Throws<LedgerValidationException>(() => new Money(100, "USD").Add(new Money(100, "EUR")));
        Assert.Equal(LedgerErrorCodes.CurrencyMismatch, ex.Code);
    }

    [Fact]
    public void Constructor_RejectsUnknownCurrency()
    {
        var ex = Assert.Throws<LedgerValidationException>(() => new Money(1, "ZZZ"));
        Assert.Equal(LedgerErrorCodes.InvalidCurrency, ex.Code);
    }

    [Fact]
    public void ZeroDecimalCurrency_UsesExponentZero()
    {
        Assert.Equal(0, CurrencyCatalog.GetMinorUnitExponent("JPY"));
        Assert.Equal("1500 JPY", new Money(1500, "JPY").ToMajorString());
    }

    [Fact]
    public void TwoDecimalCurrency_FormatsMajorUnitsWithoutFloatingPoint()
    {
        Assert.Equal("12.05 USD", new Money(1205, "USD").ToMajorString());
        Assert.Equal("-0.01 USD", new Money(-1, "USD").ToMajorString());
    }

    [Fact]
    public void ThreeDecimalCurrency_FormatsMinorUnits()
    {
        Assert.Equal(3, CurrencyCatalog.GetMinorUnitExponent("BHD"));
        Assert.Equal("1.005 BHD", new Money(1005, "BHD").ToMajorString());
    }

    [Fact]
    public void Comparison_RequiresSameCurrency()
    {
        Assert.True(new Money(5, "GBP") > new Money(4, "GBP"));
        Assert.Throws<LedgerValidationException>(() => new Money(5, "GBP").CompareTo(new Money(5, "USD")));
    }

    [Fact]
    public void Negate_And_Abs_PreserveCurrency()
    {
        var value = new Money(-42, "CAD");
        Assert.Equal(42, value.Abs().AmountMinor);
        Assert.Equal(42, value.Negate().AmountMinor);
    }
}
