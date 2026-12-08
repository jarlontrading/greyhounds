using System.Collections.Concurrent;

namespace RacingTrader.Web.Services;

internal sealed class ResultProcessingGate
{
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _gates = new();

    public async Task<IDisposable> EnterAsync(long eventId, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd(eventId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
