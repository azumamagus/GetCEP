using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Providers;

namespace GetCEP.Internal
{
    /// <summary>
    /// Executa uma consulta usando "hedged requests":
    /// Sequential = hedge infinito, Parallel = hedge zero, Hedged = hedge configurável.
    /// Implementado com callbacks (sem async/await) para funcionar igual do .NET 4.0 ao .NET 8+.
    /// Nenhuma continuação captura SynchronizationContext, portanto a API síncrona não sofre deadlock.
    /// </summary>
    internal sealed class LookupOperation
    {
        private readonly CepClient _client;
        private readonly string _cep;
        private readonly ProviderSlot[] _order;
        private readonly CepLookupStrategy _strategy;
        private readonly CancellationToken _userToken;
        private readonly bool _cacheNotFound;
        private readonly TaskCompletionSource<CepResult> _tcs = new TaskCompletionSource<CepResult>();
        private readonly CancellationTokenSource _inFlightCts = new CancellationTokenSource();
        private readonly List<ProviderAttempt> _attempts;
        private readonly object _gate = new object();
        private readonly long _startTimestamp = Stopwatch.GetTimestamp();

        private CancellationTokenRegistration _userRegistration;
        private Timer? _hedgeTimer;
        private Timer? _totalTimer;
        private int _next;
        private int _inFlight;
        private bool _done;
        private bool _sawNotFound;

        public LookupOperation(CepClient client, string cep, ProviderSlot[] order, CepLookupStrategy strategy, bool cacheNotFound, CancellationToken userToken)
        {
            _client = client;
            _cep = cep;
            _order = order;
            _strategy = strategy;
            _cacheNotFound = cacheNotFound;
            _userToken = userToken;
            _attempts = new List<ProviderAttempt>(order.Length);
        }

        public Task<CepResult> Task => _tcs.Task;

        public void Start()
        {
            var total = _client.TotalTimeout;
            if (total > TimeSpan.Zero && total != TransportHelpers.Infinite)
                _totalTimer = new Timer(s => ((LookupOperation)s!).OnTotalTimeout(), this, total, TransportHelpers.Infinite);

            if (_userToken.CanBeCanceled)
                _userRegistration = _userToken.Register(s => ((LookupOperation)s!).OnUserCanceled(), this);

            var initial = _strategy == CepLookupStrategy.Parallel ? _order.Length : 1;
            for (var i = 0; i < initial; i++)
            {
                if (!LaunchNext()) break;
            }
        }

        private bool LaunchNext()
        {
            ProviderSlot slot;
            lock (_gate)
            {
                if (_done || _next >= _order.Length) return false;
                slot = _order[_next++];
                _inFlight++;
            }

            var started = Stopwatch.GetTimestamp();
            Task<CepHttpResponse> task;
            try
            {
                var request = slot.Provider.CreateRequest(_cep);
                task = _client.Transport.SendAsync(request, _client.ProviderTimeout, _inFlightCts.Token);
            }
            catch (Exception ex)
            {
                task = TransportHelpers.FromException<CepHttpResponse>(ex);
            }

            task.ContinueWith(
                t => OnAttemptCompleted(slot, started, t),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            if (_strategy == CepLookupStrategy.Hedged) ArmHedge(slot);
            return true;
        }

        private void ArmHedge(ProviderSlot slot)
        {
            lock (_gate)
            {
                if (_done || _next >= _order.Length) return;
                var delay = _client.GetHedgeDelay(slot);
                if (_hedgeTimer == null)
                    _hedgeTimer = new Timer(s => ((LookupOperation)s!).LaunchNext(), this, delay, TransportHelpers.Infinite);
                else
                    _hedgeTimer.Change(delay, TransportHelpers.Infinite);
            }
        }

        private void OnAttemptCompleted(ProviderSlot slot, long started, Task<CepHttpResponse> task)
        {
            var elapsedTicks = Stopwatch.GetTimestamp() - started;
            var elapsed = ToTimeSpan(elapsedTicks);
            AttemptStatus status;
            Endereco? found = null;
            string? error = null;
            Exception? exception = null;

            if (task.IsCanceled || (task.IsFaulted && TransportHelpers.Unwrap(task.Exception!) is OperationCanceledException))
            {
                // Requisição abortada (outro provedor venceu, timeout total ou cancelamento): o tempo decorrido é um limite inferior
                // da latência real, útil para não manter em primeiro lugar um provedor que sempre perde.
                if (elapsedTicks > slot.GetLatency(Stopwatch.GetTimestamp())) slot.ReportLatency(elapsedTicks);
                lock (_gate) _inFlight--;
                return;
            }

            if (task.IsFaulted)
            {
                exception = TransportHelpers.Unwrap(task.Exception!);
                status = exception is TimeoutException ? AttemptStatus.Timeout : AttemptStatus.Failed;
                error = exception.Message;
                slot.ReportFailure();
            }
            else
            {
                var response = task.Result;
                if (response.StatusCode == 429)
                {
                    status = AttemptStatus.RateLimited;
                    error = "HTTP 429 - limite de requisições atingido.";
                    slot.ReportRateLimited(response.RetryAfter);
                }
                else if (response.StatusCode >= 500)
                {
                    status = AttemptStatus.Failed;
                    error = $"HTTP {response.StatusCode}.";
                    slot.ReportFailure();
                }
                else
                {
                    try
                    {
                        var parsed = slot.Provider.Parse(_cep, response);
                        switch (parsed.Kind)
                        {
                            case CepProviderResultKind.Found:
                                found = parsed.Endereco!;
                                EnderecoNormalizer.Apply(found, _cep, slot.Name);
                                status = AttemptStatus.Success;
                                slot.ReportSuccess();
                                break;
                            case CepProviderResultKind.NotFound:
                                status = AttemptStatus.NotFound;
                                slot.ReportSuccess();
                                break;
                            default:
                                status = AttemptStatus.Failed;
                                error = parsed.ErrorMessage ?? "Erro do provedor.";
                                slot.ReportFailure();
                                break;
                        }
                    }
                    catch (Exception ex)
                    {
                        status = AttemptStatus.Failed;
                        exception = ex;
                        error = "Resposta inválida: " + ex.Message;
                        slot.ReportFailure();
                    }
                }
            }

            // Respostas válidas medem a latência real; falhas contam como o pior caso para o provedor descer na fila.
            slot.ReportLatency(status == AttemptStatus.Success || status == AttemptStatus.NotFound
                ? elapsedTicks
                : Math.Max(elapsedTicks, ProviderSlot.ToStopwatchTicks(_client.ProviderTimeout)));

            CepResult? final = null;
            var launch = false;
            lock (_gate)
            {
                _inFlight--;
                if (_done) return;

                _attempts.Add(new ProviderAttempt(slot.Name, status, elapsed, error, exception));

                if (status == AttemptStatus.Success)
                {
                    _done = true;
                    final = CepResult.Found(_cep, found!, SnapshotAttempts(), Elapsed(_startTimestamp));
                }
                else
                {
                    if (status == AttemptStatus.NotFound)
                    {
                        _sawNotFound = true;
                        if (!_client.ContinueOnNotFound)
                        {
                            _done = true;
                            final = CepResult.NotFound(_cep, SnapshotAttempts(), Elapsed(_startTimestamp));
                        }
                    }

                    if (!_done)
                    {
                        if (_next < _order.Length)
                        {
                            launch = true;
                        }
                        else if (_inFlight == 0)
                        {
                            _done = true;
                            final = _sawNotFound
                                ? CepResult.NotFound(_cep, SnapshotAttempts(), Elapsed(_startTimestamp))
                                : CepResult.Failed(_cep, "Nenhum provedor conseguiu consultar o CEP.", SnapshotAttempts(), Elapsed(_startTimestamp));
                        }
                    }
                }
            }

            if (final != null) Complete(final);
            else if (launch) LaunchNext();
        }

        private void OnTotalTimeout()
        {
            CepResult final;
            lock (_gate)
            {
                if (_done) return;
                _done = true;
                final = _sawNotFound
                    ? CepResult.NotFound(_cep, SnapshotAttempts(), Elapsed(_startTimestamp))
                    : CepResult.Failed(_cep, $"Tempo limite total de {(int)_client.TotalTimeout.TotalMilliseconds} ms excedido.", SnapshotAttempts(), Elapsed(_startTimestamp));
            }
            Complete(final);
        }

        private void OnUserCanceled()
        {
            lock (_gate)
            {
                if (_done) return;
                _done = true;
            }
            Cleanup();
            _tcs.TrySetCanceled();
        }

        private void Complete(CepResult result)
        {
            Cleanup();
            if (result.Success) _client.StoreInCache(result.Cep, result.Data!);
            else if (_cacheNotFound && result.Status == CepStatus.NotFound) _client.StoreNotFound(result);
            _tcs.TrySetResult(result);
        }

        private void Cleanup()
        {
            _hedgeTimer?.Dispose();
            _totalTimer?.Dispose();
            _userRegistration.Dispose();
            try
            {
                _inFlightCts.Cancel(); // aborta requisições ainda em andamento
            }
            catch (AggregateException)
            {
            }
        }

        private IList<ProviderAttempt> SnapshotAttempts() => new ReadOnlyCollection<ProviderAttempt>(_attempts.ToArray());

        private static TimeSpan Elapsed(long startTimestamp) => ToTimeSpan(Stopwatch.GetTimestamp() - startTimestamp);

        private static TimeSpan ToTimeSpan(long stopwatchTicks) =>
            TimeSpan.FromTicks((long)(stopwatchTicks * (TimeSpan.TicksPerSecond / (double)Stopwatch.Frequency)));
    }
}
