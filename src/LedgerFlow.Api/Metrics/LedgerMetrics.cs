using System.Diagnostics;
using System.Globalization;
using System.Text;
using LedgerFlow.Infrastructure.Services;

namespace LedgerFlow.Api.Metrics;

public sealed class LedgerMetrics : ILedgerMetrics
{
    private long _accountsOpened;
    private long _accountsFrozen;
    private long _accountsUnfrozen;
    private long _journalsPosted;
    private long _journalsReversed;
    private long _concurrencyConflicts;
    private long _idempotentReplays;
    private long _validationRejected;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    public void AccountOpened() => Interlocked.Increment(ref _accountsOpened);

    public void AccountFrozen() => Interlocked.Increment(ref _accountsFrozen);

    public void AccountUnfrozen() => Interlocked.Increment(ref _accountsUnfrozen);

    public void JournalPosted() => Interlocked.Increment(ref _journalsPosted);

    public void JournalReversed() => Interlocked.Increment(ref _journalsReversed);

    public void ConcurrencyConflict() => Interlocked.Increment(ref _concurrencyConflicts);

    public void IdempotentReplay() => Interlocked.Increment(ref _idempotentReplays);

    public void ValidationRejected() => Interlocked.Increment(ref _validationRejected);

    public MetricsSnapshot Snapshot() =>
        new(
            Interlocked.Read(ref _accountsOpened),
            Interlocked.Read(ref _accountsFrozen),
            Interlocked.Read(ref _accountsUnfrozen),
            Interlocked.Read(ref _journalsPosted),
            Interlocked.Read(ref _journalsReversed),
            Interlocked.Read(ref _concurrencyConflicts),
            Interlocked.Read(ref _idempotentReplays),
            Interlocked.Read(ref _validationRejected),
            _startedAt,
            DateTimeOffset.UtcNow,
            Process.GetCurrentProcess().WorkingSet64);

    public string ToPrometheus()
    {
        var snap = Snapshot();
        var sb = new StringBuilder();
        AppendCounter(sb, "ledgerflow_accounts_opened_total", "Accounts opened.", snap.AccountsOpened);
        AppendCounter(sb, "ledgerflow_accounts_frozen_total", "Accounts frozen.", snap.AccountsFrozen);
        AppendCounter(sb, "ledgerflow_accounts_unfrozen_total", "Accounts unfrozen.", snap.AccountsUnfrozen);
        AppendCounter(sb, "ledgerflow_journal_entries_posted_total", "Journal entries posted.", snap.JournalsPosted);
        AppendCounter(sb, "ledgerflow_journal_entries_reversed_total", "Journal entries reversed.", snap.JournalsReversed);
        AppendCounter(sb, "ledgerflow_concurrency_conflicts_total", "Optimistic concurrency conflicts.", snap.ConcurrencyConflicts);
        AppendCounter(sb, "ledgerflow_idempotent_replays_total", "Idempotent request replays.", snap.IdempotentReplays);
        AppendCounter(sb, "ledgerflow_validation_rejections_total", "Journal validation rejections.", snap.ValidationRejected);
        sb.AppendLine("# HELP ledgerflow_process_working_set_bytes Process working set.");
        sb.AppendLine("# TYPE ledgerflow_process_working_set_bytes gauge");
        sb.Append("ledgerflow_process_working_set_bytes ");
        sb.AppendLine(snap.WorkingSetBytes.ToString(CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    private static void AppendCounter(StringBuilder sb, string name, string help, long value)
    {
        sb.Append("# HELP ");
        sb.Append(name);
        sb.Append(' ');
        sb.AppendLine(help);
        sb.Append("# TYPE ");
        sb.Append(name);
        sb.AppendLine(" counter");
        sb.Append(name);
        sb.Append(' ');
        sb.AppendLine(value.ToString(CultureInfo.InvariantCulture));
    }
}

public sealed record MetricsSnapshot(
    long AccountsOpened,
    long AccountsFrozen,
    long AccountsUnfrozen,
    long JournalsPosted,
    long JournalsReversed,
    long ConcurrencyConflicts,
    long IdempotentReplays,
    long ValidationRejected,
    DateTimeOffset StartedAt,
    DateTimeOffset GeneratedAt,
    long WorkingSetBytes);
