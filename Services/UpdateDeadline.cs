namespace TaikoDiveLauncher.Services;

internal sealed class UpdateDeadline(Func<DateTimeOffset> now)
{
    // 日本時間で一斉に終了する。PC のタイムゾーンには依存しない。
    internal static readonly DateTimeOffset End = new(2027, 1, 1, 0, 0, 0, TimeSpan.FromHours(9));
    internal static readonly UpdateDeadline Default = new(() => DateTimeOffset.UtcNow);
    internal const string EndedMessage = "ランチャー、TaikoDive本体、アセットのアップデート機能は、2026年12月31日で終了しました。";

    internal TimeSpan Remaining => End - now();
    internal bool HasEnded => Remaining <= TimeSpan.Zero;

    internal void EnsureActive()
    {
        if (HasEnded) throw new InvalidOperationException(EndedMessage);
    }

    // 期限をまたぐ通信と展開を中止する。ファイルの復元処理には渡さない。
    internal CancellationTokenSource? Limit(CancellationToken token)
    {
        TimeSpan remaining = Remaining;
        if (remaining.TotalMilliseconds > uint.MaxValue - 1) return null; // CancelAfter の上限
        var source = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (remaining <= TimeSpan.Zero) source.Cancel();
        else source.CancelAfter(remaining);
        return source;
    }
}
