using LedgerFlow.Core.Domain;
using LedgerFlow.Core.Projections;

namespace LedgerFlow.Core.Accounting;

public sealed record TrialBalanceLine(
    Guid AccountId,
    string Name,
    AccountType Type,
    string Currency,
    long DebitMinor,
    long CreditMinor,
    long BalanceMinor);

public sealed record CurrencyTrialBalance(
    string Currency,
    IReadOnlyList<TrialBalanceLine> Accounts,
    long TotalDebitsMinor,
    long TotalCreditsMinor,
    bool Balanced);

public sealed record TrialBalanceReport(
    DateTimeOffset GeneratedAt,
    IReadOnlyList<CurrencyTrialBalance> Currencies,
    bool Balanced);

public static class TrialBalance
{
    public static TrialBalanceReport Compute(IEnumerable<AccountState> accounts, DateTimeOffset generatedAt)
    {
        var currencies = accounts
            .GroupBy(a => a.Currency, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var lines = group
                    .OrderBy(a => a.Name, StringComparer.Ordinal)
                    .ThenBy(a => a.Id)
                    .Select(ToLine)
                    .ToArray();

                var totalDebits = lines.Sum(l => l.DebitMinor);
                var totalCredits = lines.Sum(l => l.CreditMinor);
                return new CurrencyTrialBalance(
                    group.Key,
                    lines,
                    totalDebits,
                    totalCredits,
                    totalDebits == totalCredits);
            })
            .ToArray();

        return new TrialBalanceReport(generatedAt, currencies, currencies.All(c => c.Balanced));
    }

    public static TrialBalanceLine ToLine(AccountState account)
    {
        long debit = 0;
        long credit = 0;
        var balance = account.BalanceMinor;

        if (account.Type.IsDebitNormal())
        {
            if (balance >= 0)
            {
                debit = balance;
            }
            else
            {
                credit = -balance;
            }
        }
        else
        {
            if (balance >= 0)
            {
                credit = balance;
            }
            else
            {
                debit = -balance;
            }
        }

        return new TrialBalanceLine(
            account.Id,
            account.Name,
            account.Type,
            account.Currency,
            debit,
            credit,
            balance);
    }
}
