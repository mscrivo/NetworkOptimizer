using FluentAssertions;
using NetworkOptimizer.Core.Enums;
using NetworkOptimizer.Monitoring.Probes;
using Xunit;

namespace NetworkOptimizer.Monitoring.Tests.Probes;

public class ProbeAddressCacheTests
{
    private const string Host = "region.example.com";
    private static readonly ProbeTarget Target = new(Host, ProbeMode.Icmp);

    private readonly Clock _clock = new();
    private readonly ProbeAddressCache _cache;
    private readonly List<string> _pinged = [];
    private readonly HashSet<string> _dead = [];
    private string? _resolvesTo = "192.0.2.10";

    public ProbeAddressCacheTests() => _cache = new ProbeAddressCache(_clock);

    [Fact]
    public async Task Hostname_IsLookedUpOnceThenReused()
    {
        await PingAsync(Target);
        var second = await PingAsync(Target);

        _pinged.Should().Equal(Host, "192.0.2.10");
        second.Target.Should().Be(Target);
        second.ResolvedAddress.Should().Be("192.0.2.10");
    }

    [Fact]
    public async Task Hostname_IsLookedUpAgainOnceTheAnswerIsOld()
    {
        await PingAsync(Target);
        _clock.Now += ProbeAddressCache.ReuseFor;
        await PingAsync(Target);

        _pinged.Should().Equal(Host, Host);
    }

    [Fact]
    public async Task RetiredAddress_IsReplacedWithinTheSameProbe()
    {
        await PingAsync(Target);
        _dead.Add("192.0.2.10");
        _resolvesTo = "192.0.2.20";

        var result = await PingAsync(Target);
        await PingAsync(Target);

        result.Success.Should().BeTrue();
        result.ResolvedAddress.Should().Be("192.0.2.20");
        _pinged.Should().Equal(Host, "192.0.2.10", Host, "192.0.2.20");
    }

    [Fact]
    public async Task Outage_IsReportedAndLeavesNothingRemembered()
    {
        await PingAsync(Target);
        _dead.Add("192.0.2.10");

        (await PingAsync(Target)).Success.Should().BeFalse();
        await PingAsync(Target);

        _pinged.Should().Equal(Host, "192.0.2.10", Host, Host);
    }

    [Fact]
    public async Task EachSource_KeepsItsOwnAnswer()
    {
        await PingAsync(Target with { SourceInterface = "eth3" });
        await PingAsync(Target with { SourceInterface = "eth4" });

        _pinged.Should().Equal(Host, Host);
    }

    [Fact]
    public async Task ProbeThatReportsNoAddress_AlwaysGoesByName()
    {
        _resolvesTo = null;

        await PingAsync(Target);
        await PingAsync(Target);

        _pinged.Should().Equal(Host, Host);
    }

    [Fact]
    public async Task CancelledProbe_IsNotRunAgain()
    {
        await PingAsync(Target);
        _dead.Add("192.0.2.10");

        await PingAsync(Target, new CancellationToken(canceled: true));

        _pinged.Should().Equal(Host, "192.0.2.10");
    }

    private Task<PingProbeResult> PingAsync(ProbeTarget target, CancellationToken ct = default) =>
        _cache.PingAsync(target, t =>
        {
            _pinged.Add(t.Address);
            var address = t.Address == Host ? _resolvesTo : t.Address;
            return Task.FromResult(new PingProbeResult
            {
                Target = t,
                Vantage = ProbeVantage.Server,
                Sent = 3,
                Received = address != null && _dead.Contains(address) ? 0 : 3,
                Timestamp = _clock.Now.UtcDateTime,
                // As the ping parser does: no address when it is the one that was asked for.
                ResolvedAddress = address == t.Address ? null : address
            });
        }, ct);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
