using System.Collections.Concurrent;
using System.Net;

namespace NetworkOptimizer.Monitoring.Probes;

/// <summary>
/// Lets a target that is pinged every few seconds by hostname reuse the address its last ping reported,
/// so its name is looked up once per <see cref="ReuseFor"/> instead of on every probe.
/// </summary>
/// <remarks>
/// Some names move between addresses (AWS regional endpoints do), so an address that stops answering is
/// forgotten and the same probe runs again by name. A loss is therefore only ever reported by a ping that
/// looked the name up. TCP probes report no address and always go by name.
/// </remarks>
internal sealed class ProbeAddressCache(TimeProvider? time = null)
{
    internal static readonly TimeSpan ReuseFor = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    // Keyed by the whole target: each WAN's source may be given its own answer.
    private readonly ConcurrentDictionary<ProbeTarget, (string Address, DateTimeOffset At)> _known = new();

    /// <summary>Runs <paramref name="ping"/> against the target's remembered address, or its name when there is none.</summary>
    public async Task<PingProbeResult> PingAsync(
        ProbeTarget target, Func<ProbeTarget, Task<PingProbeResult>> ping, CancellationToken ct = default)
    {
        if (IPAddress.TryParse(target.Address, out _))
            return await ping(target);

        if (_known.TryGetValue(target, out var known) && _time.GetUtcNow() - known.At < ReuseFor)
        {
            var reused = await ping(target with { Address = known.Address });
            if (reused.Success || ct.IsCancellationRequested)
                return reused with { Target = target, ResolvedAddress = known.Address };
        }

        _known.TryRemove(target, out _);
        var result = await ping(target);
        if (result.Success && IPAddress.TryParse(result.ResolvedAddress, out _))
            _known[target] = (result.ResolvedAddress, _time.GetUtcNow());
        return result;
    }
}
