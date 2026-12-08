using System.Runtime.CompilerServices;

namespace RacingTrader.Web.Services;

internal static class ResultSourceRace
{
    public static async IAsyncEnumerable<ResultPage> ReadAsync(
        IReadOnlyList<Func<CancellationToken, Task<IReadOnlyList<ResultPage>>>> sources,
        Action<Exception> onFailure,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var pending = sources.Select(source => Run(source, budget.Token)).ToList();
        try
        {
            while (pending.Count > 0)
            {
                var completed = await Task.WhenAny(pending).WaitAsync(cancellationToken);
                pending.Remove(completed);
                var results = await completed;
                foreach (var result in results) yield return result;
            }
        }
        finally { budget.Cancel(); }

        async Task<IReadOnlyList<ResultPage>> Run(Func<CancellationToken, Task<IReadOnlyList<ResultPage>>> source, CancellationToken token)
        {
            try { return await source(token).WaitAsync(token); }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            { onFailure(ex); return []; }
        }
    }
}
