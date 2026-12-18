using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Internal;
using GetCEP.Providers;

namespace GetCEP
{
    /// <summary>Contrato do cliente de CEP (útil para injeção de dependência e mocks).</summary>
    public interface ICepClient
    {
        /// <summary>Consulta o CEP usando os provedores configurados, com fallback automático.</summary>
        Task<CepResult> GetAsync(string cep, CancellationToken cancellationToken = default);

        /// <summary>Consulta o CEP em um provedor específico (sem fallback e sem leitura de cache).</summary>
        Task<CepResult> GetFromProviderAsync(string cep, string providerName, CancellationToken cancellationToken = default);

        /// <summary>Versão síncrona de <see cref="GetAsync"/>.</summary>
        CepResult Get(string cep);

        /// <summary>Versão síncrona de <see cref="GetFromProviderAsync"/>.</summary>
        CepResult GetFromProvider(string cep, string providerName);
    }

    /// <summary>
    /// Cliente de consulta de CEP. Thread-safe: crie uma vez e reutilize (ou use <see cref="Default"/>).
    /// Criar várias instâncias também é barato: por padrão todas compartilham as conexões HTTP do processo.
    /// </summary>
    public sealed class CepClient : ICepClient, IDisposable
    {
        private static readonly Lazy<CepClient> DefaultInstance = new Lazy<CepClient>(() => new CepClient());
        private static readonly Endereco NotFoundMarker = new Endereco();
        private static readonly long MinHedgeTicks = ProviderSlot.ToStopwatchTicks(TimeSpan.FromMilliseconds(400));
        private static readonly long SlowMarginTicks = ProviderSlot.ToStopwatchTicks(TimeSpan.FromMilliseconds(300));
#if NETFRAMEWORK
        private static int _tls12Configured;
#endif

        private readonly ProviderSlot[] _slots;
        private readonly string[] _names;
        private readonly ICepCache? _cache;
        private readonly SyncCepCache? _syncCache;
        private readonly TimeSpan _cacheTimeout;
        private static readonly TimeSpan MaxTimer = TimeSpan.FromMilliseconds(int.MaxValue);
        private readonly MemoryCepCache? _notFoundCache;
        private readonly bool _adaptive;
        private readonly Dictionary<string, SharedLookup> _inFlight = new Dictionary<string, SharedLookup>(StringComparer.Ordinal);

        /// <summary>Instância compartilhada com a configuração padrão.</summary>
        public static CepClient Default => DefaultInstance.Value;

        /// <summary>Cria o cliente com a configuração padrão.</summary>
        public CepClient() : this(new CepClientOptions())
        {
        }

        /// <summary>Cria o cliente com a configuração informada.</summary>
        public CepClient(CepClientOptions options) : this(options, null)
        {
        }

        internal CepClient(CepClientOptions options, IHttpTransport? transport)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.Providers.Count == 0) throw new ArgumentException("Informe ao menos um provedor.", nameof(options));
            if (options.ProviderTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "ProviderTimeout deve ser positivo.");
            if (options.HedgeDelay < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "HedgeDelay não pode ser negativo.");
            if (options.CacheTimeout <= TimeSpan.Zero && options.CacheTimeout != TransportHelpers.Infinite)
                throw new ArgumentOutOfRangeException(nameof(options), "CacheTimeout deve ser positivo (ou Timeout.InfiniteTimeSpan).");
            if (options.ProviderTimeout > MaxTimer || options.HedgeDelay > MaxTimer || options.TotalTimeout > MaxTimer || options.CacheTimeout > MaxTimer)
                throw new ArgumentOutOfRangeException(nameof(options), $"Tempos limite não podem passar de {MaxTimer.TotalDays:0} dias.");

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _slots = new ProviderSlot[options.Providers.Count];
            for (var i = 0; i < _slots.Length; i++)
            {
                var provider = options.Providers[i] ?? throw new ArgumentException("A lista de provedores contém um item nulo.", nameof(options));
                if (!names.Add(provider.Name)) throw new ArgumentException($"Provedor duplicado: {provider.Name}.", nameof(options));
                _slots[i] = new ProviderSlot(provider, options.CircuitBreakerThreshold, options.CircuitBreakerDuration);
            }

            _names = Array.ConvertAll(_slots, s => s.Name);
            ProviderNames = new ReadOnlyCollection<string>(_names);
            Strategy = options.Strategy;
            HedgeDelay = options.HedgeDelay;
            ProviderTimeout = options.ProviderTimeout;
            TotalTimeout = options.TotalTimeout;
            ContinueOnNotFound = options.ContinueOnNotFound;
            _cache = options.Cache;
            _syncCache = _cache as SyncCepCache;
            _cacheTimeout = options.CacheTimeout;
            _adaptive = options.AdaptiveRouting;
            if (options.NotFoundCacheDuration > TimeSpan.Zero)
                _notFoundCache = new MemoryCepCache(256, options.NotFoundCacheDuration);

#if NETFRAMEWORK
            if (options.EnableTls12) EnsureTls12();
            Transport = transport ?? new WebRequestTransport(options.UserAgent, options.Proxy);
#else
            Transport = transport ?? new HttpClientTransport(options.HttpClient, options.Proxy, options.UserAgent);
#endif
        }

        /// <summary>Nomes dos provedores, na ordem de prioridade.</summary>
        public IList<string> ProviderNames { get; }

        /// <summary>Estratégia de fallback em uso.</summary>
        public CepLookupStrategy Strategy { get; }

        internal TimeSpan HedgeDelay { get; }
        internal TimeSpan ProviderTimeout { get; }
        internal TimeSpan TotalTimeout { get; }
        internal bool ContinueOnNotFound { get; }
        internal IHttpTransport Transport { get; }

        /// <inheritdoc/>
        /// <remarks>
        /// Consultas simultâneas ao mesmo CEP compartilham uma única ida à rede; cada chamador recebe sua própria cópia do endereço
        /// e pode cancelar de forma independente (a requisição só é abortada quando todos cancelam).
        /// </remarks>
        public Task<CepResult> GetAsync(string cep, CancellationToken cancellationToken = default)
        {
            if (!CepUtil.TryNormalize(cep, out var normalized))
                return TransportHelpers.FromResult(CepResult.Invalid(cep));

            if (_syncCache != null)
            {
                var cached = TryGetSync(_syncCache, normalized);
                if (cached != null) return TransportHelpers.FromResult(CepResult.FromCacheHit(normalized, cached));
            }
            else if (_cache != null)
            {
                if (cancellationToken.IsCancellationRequested) return Canceled();
                return CacheRead.Start(this, _cache, normalized, _cacheTimeout, cancellationToken);
            }

            return LookupNetwork(normalized, cancellationToken);
        }

        /// <summary>Consulta após o cache de endereços: cache negativo e, então, rede (com single-flight).</summary>
        internal Task<CepResult> LookupNetwork(string normalized, CancellationToken cancellationToken)
        {
            if (_notFoundCache != null && _notFoundCache.TryGet(normalized, out _))
                return TransportHelpers.FromResult(CepResult.NotFoundFromCache(normalized));

            if (cancellationToken.IsCancellationRequested) return Canceled();

            SharedLookup shared;
            bool created;
            lock (_inFlight)
            {
                created = !_inFlight.TryGetValue(normalized, out shared!);
                if (created)
                {
                    shared = new SharedLookup(this, normalized);
                    _inFlight.Add(normalized, shared);
                }
                shared.Waiters++;
            }

            var task = shared.Attach(cancellationToken);
            if (created) shared.Start(OrderByHealth(), Strategy);
            return task;
        }

        /// <inheritdoc/>
        public Task<CepResult> GetFromProviderAsync(string cep, string providerName, CancellationToken cancellationToken = default)
        {
            if (!CepUtil.TryNormalize(cep, out var normalized))
                return TransportHelpers.FromResult(CepResult.Invalid(cep));

            var slot = Array.Find(_slots, s => string.Equals(s.Name, providerName, StringComparison.OrdinalIgnoreCase));
            if (slot == null)
                throw new ArgumentException($"Provedor '{providerName}' não configurado. Disponíveis: {string.Join(", ", _names)}.", nameof(providerName));

            return Run(normalized, new[] { slot }, CepLookupStrategy.Sequential, false, cancellationToken);
        }

        /// <inheritdoc/>
        public CepResult Get(string cep) => Wait(GetAsync(cep));

        /// <inheritdoc/>
        public CepResult GetFromProvider(string cep, string providerName) => Wait(GetFromProviderAsync(cep, providerName));

        /// <summary>Libera o HttpClient criado internamente para proxy (o compartilhado e o informado pelo usuário não são descartados).</summary>
        public void Dispose()
        {
            Transport.Dispose();
        }

        private static Endereco? TryGetSync(SyncCepCache cache, string cep)
        {
            try
            {
                return cache.TryGet(cep, out var cached) && cached != null ? cached.Clone() : null;
            }
            catch
            {
                return null; // cache indisponível: segue para a rede
            }
        }

        internal void StoreInCache(string cep, Endereco endereco)
        {
            if (_cache == null) return;
            try
            {
                if (_syncCache != null)
                {
                    _syncCache.Set(cep, endereco.Clone());
                    return;
                }

                // Sem aguardar e fora desta thread: gravar no cache (mesmo um SetAsync que bloqueia) não atrasa a resposta.
                var cache = _cache;
                var copy = endereco.Clone();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        var write = cache.SetAsync(cep, copy, CancellationToken.None);
                        if (write == null) return;
                        if (write.IsCompleted) _ = write.Exception;
                        else write.ContinueWith(ObserveFault, CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    }
                    catch
                    {
                        // Falha de cache externo não deve derrubar a consulta.
                    }
                });
            }
            catch
            {
                // Falha de cache não deve derrubar a consulta.
            }
        }

        private static readonly Action<Task> ObserveFault = t => _ = t.Exception;

        internal void StoreNotFound(CepResult result)
        {
            if (_notFoundCache == null || result.Attempts.Count == 0) return;
            foreach (var attempt in result.Attempts)
            {
                if (attempt.Status != AttemptStatus.NotFound) return; // só memoriza quando ninguém falhou
            }
            _notFoundCache.Set(result.Cep, NotFoundMarker);
        }

        /// <summary>Atraso do hedge: ~3x a latência observada do provedor (mín. 400 ms, máx. ProviderTimeout).</summary>
        internal TimeSpan GetHedgeDelay(ProviderSlot slot)
        {
            if (!_adaptive) return HedgeDelay;
            var latency = slot.GetLatency(Stopwatch.GetTimestamp());
            if (latency == 0) return HedgeDelay;

            var ticks = Math.Max(latency * 3, MinHedgeTicks);
            var delay = TimeSpan.FromTicks((long)(ticks * (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency)));
            return delay < ProviderTimeout ? delay : ProviderTimeout;
        }

        internal void CompleteShared(SharedLookup shared)
        {
            lock (_inFlight)
            {
                if (_inFlight.TryGetValue(shared.Cep, out var current) && ReferenceEquals(current, shared))
                    _inFlight.Remove(shared.Cep);
            }
        }

        /// <summary>Chamado quando um chamador cancela: aborta a consulta somente se não restar ninguém esperando.</summary>
        internal void LeaveShared(SharedLookup shared)
        {
            lock (_inFlight)
            {
                if (--shared.Waiters > 0) return;
                if (_inFlight.TryGetValue(shared.Cep, out var current) && ReferenceEquals(current, shared))
                    _inFlight.Remove(shared.Cep);
            }
            shared.Cancel();
        }

        internal Task<CepResult> Run(string cep, ProviderSlot[] order, CepLookupStrategy strategy, bool cacheNotFound, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested) return Canceled();

            var operation = new LookupOperation(this, cep, order, strategy, cacheNotFound, cancellationToken);
            operation.Start();
            return operation.Task;
        }

        private static Task<CepResult> Canceled()
        {
            var canceled = new TaskCompletionSource<CepResult>();
            canceled.SetCanceled();
            return canceled.Task;
        }

        /// <summary>
        /// Ordem de execução: provedores saudáveis na ordem configurada (com roteamento adaptativo, os claramente lentos descem),
        /// depois os com circuito aberto.
        /// </summary>
        private ProviderSlot[] OrderByHealth()
        {
            var now = Stopwatch.GetTimestamp();
            var ordered = new ProviderSlot[_slots.Length];
            int head = 0, tail = _slots.Length;
            for (var i = 0; i < _slots.Length; i++)
            {
                if (!_slots[i].IsOpen(now)) ordered[head++] = _slots[i];
            }

            if (head < _slots.Length)
            {
                for (var i = _slots.Length - 1; i >= 0; i--)
                {
                    if (_slots[i].IsOpen(now)) ordered[--tail] = _slots[i];
                }
            }

            if (_adaptive && head > 1) DemoteSlow(ordered, head, now);
            return ordered;
        }

        private static void DemoteSlow(ProviderSlot[] ordered, int count, long now)
        {
            long best = long.MaxValue;
            for (var i = 0; i < count; i++)
            {
                var latency = ordered[i].GetLatency(now);
                if (latency > 0 && latency < best) best = latency;
            }
            if (best == long.MaxValue) return;

            var threshold = Math.Max(best * 3, best + SlowMarginTicks);
            ProviderSlot[]? slow = null;
            int fast = 0, slowCount = 0;
            for (var i = 0; i < count; i++)
            {
                var slot = ordered[i];
                if (slot.GetLatency(now) > threshold)
                {
                    slow ??= new ProviderSlot[count];
                    slow[slowCount++] = slot;
                }
                else
                {
                    ordered[fast++] = slot;
                }
            }
            if (slow != null) Array.Copy(slow, 0, ordered, fast, slowCount);
        }

        private static CepResult Wait(Task<CepResult> task)
        {
#if NET40
            try
            {
                return task.Result;
            }
            catch (AggregateException ex)
            {
                throw TransportHelpers.Unwrap(ex);
            }
#else
            return task.GetAwaiter().GetResult();
#endif
        }

#if NETFRAMEWORK
        private static void EnsureTls12()
        {
            if (Interlocked.Exchange(ref _tls12Configured, 1) != 0) return;
            try
            {
                const SecurityProtocolType tls12 = (SecurityProtocolType)3072;
                if ((ServicePointManager.SecurityProtocol & tls12) == 0)
                    ServicePointManager.SecurityProtocol |= tls12;
            }
            catch (NotSupportedException)
            {
                // Máquina sem .NET 4.5+ instalado: TLS 1.2 indisponível.
            }
        }
#endif
    }
}
