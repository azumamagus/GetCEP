using System;
using System.Diagnostics;
using System.Threading;
using GetCEP.Providers;

namespace GetCEP.Internal
{
    /// <summary>Provedor + estado de saúde (circuit breaker leve e latência observada, sem locks).</summary>
    internal sealed class ProviderSlot
    {
        private static readonly long SampleLifetimeTicks = ToStopwatchTicks(TimeSpan.FromMinutes(10));

        private readonly int _threshold;
        private readonly long _openTicks;
        private int _consecutiveFailures;
        private long _openUntil;
        private long _latencyTicks;
        private long _lastSample;

        public ProviderSlot(CepProvider provider, int threshold, TimeSpan openDuration)
        {
            Provider = provider;
            _threshold = threshold;
            _openTicks = ToStopwatchTicks(openDuration);
        }

        public CepProvider Provider { get; }

        public string Name => Provider.Name;

        public bool IsOpen(long now) => _threshold > 0 && now < Interlocked.Read(ref _openUntil);

        /// <summary>
        /// Latência média (EWMA) em ticks do Stopwatch, ou 0 quando não há amostra recente.
        /// Amostras antigas expiram para que provedores lentos no passado voltem a ser avaliados.
        /// </summary>
        public long GetLatency(long now)
        {
            var last = Interlocked.Read(ref _lastSample);
            if (last == 0 || now - last > SampleLifetimeTicks) return 0;
            return Interlocked.Read(ref _latencyTicks);
        }

        /// <summary>Registra uma amostra de latência (média móvel exponencial, peso 0,3 para a nova amostra).</summary>
        public void ReportLatency(long elapsedTicks)
        {
            if (elapsedTicks <= 0) elapsedTicks = 1;
            var now = Stopwatch.GetTimestamp();
            var current = GetLatency(now);
            var updated = current == 0 ? elapsedTicks : (long)(current * 0.7 + elapsedTicks * 0.3);
            Interlocked.Exchange(ref _latencyTicks, updated);
            Interlocked.Exchange(ref _lastSample, now);
        }

        public void ReportSuccess()
        {
            if (_consecutiveFailures != 0) Interlocked.Exchange(ref _consecutiveFailures, 0);
        }

        public void ReportFailure()
        {
            if (_threshold > 0 && Interlocked.Increment(ref _consecutiveFailures) >= _threshold)
                Open(_openTicks);
        }

        public void ReportRateLimited(TimeSpan? retryAfter)
        {
            if (_threshold <= 0) return;
            Interlocked.Exchange(ref _consecutiveFailures, _threshold);
            var ticks = retryAfter.HasValue && retryAfter.Value > TimeSpan.Zero
                ? ToStopwatchTicks(retryAfter.Value <= TimeSpan.FromMinutes(10) ? retryAfter.Value : TimeSpan.FromMinutes(10))
                : _openTicks;
            Open(ticks);
        }

        private void Open(long durationTicks) => Interlocked.Exchange(ref _openUntil, Stopwatch.GetTimestamp() + durationTicks);

        internal static long ToStopwatchTicks(TimeSpan value) => (long)(value.TotalSeconds * Stopwatch.Frequency);
    }
}
