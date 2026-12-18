using System;
using System.Threading;
using System.Threading.Tasks;

namespace GetCEP.Internal
{
    /// <summary>
    /// Leitura de um <see cref="ICepCache"/> assíncrono limitada por tempo: o primeiro evento entre "cache respondeu",
    /// "timeout do cache" e "chamador cancelou" decide. Cache lento, com erro ou vazio segue para a rede.
    /// O cache é invocado no ThreadPool (nunca no contexto do chamador), então um GetAsync que bloqueia
    /// não escapa do timeout e o <c>Get()</c> síncrono não sofre deadlock.
    /// Implementado com continuações (sem async/await) para funcionar também no .NET 4.0.
    /// </summary>
    internal sealed class CacheRead
    {
        private readonly CepClient _client;
        private readonly ICepCache _cache;
        private readonly string _cep;
        private readonly CancellationToken _userToken;
        private readonly CancellationTokenSource _cacheCts = new CancellationTokenSource();
        private readonly TaskCompletionSource<CepResult> _completion = new TaskCompletionSource<CepResult>();
        private Timer? _timer;
        private CancellationTokenRegistration _registration;
        private int _decided;

        private CacheRead(CepClient client, ICepCache cache, string cep, CancellationToken userToken)
        {
            _client = client;
            _cache = cache;
            _cep = cep;
            _userToken = userToken;
        }

        public static Task<CepResult> Start(CepClient client, ICepCache cache, string cep, TimeSpan timeout, CancellationToken userToken)
        {
            var operation = new CacheRead(client, cache, cep, userToken);
            operation.Arm(timeout);
            return operation._completion.Task;
        }

        private void Arm(TimeSpan timeout)
        {
            // Timeout e cancelamento são armados antes de tocar no cache.
            if (timeout != TransportHelpers.Infinite)
            {
                var timer = new Timer(s => ((CacheRead)s!).Decide(null, false), this, TransportHelpers.Infinite, TransportHelpers.Infinite);
                _timer = timer;
                timer.Change(timeout, TransportHelpers.Infinite);
                if (Volatile0(ref _decided)) timer.Dispose(); // decidido antes da publicação
            }

            if (_userToken.CanBeCanceled)
            {
                _registration = _userToken.Register(s => ((CacheRead)s!).Decide(null, true), this);
                if (Volatile0(ref _decided)) _registration.Dispose();
            }

            if (Volatile0(ref _decided)) return;

            Task.Factory.StartNew(s => ((CacheRead)s!).InvokeCache(), this, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default)
                .Unwrap()
                .ContinueWith(t => Decide(t, false), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private Task<Endereco?> InvokeCache()
        {
            return _cache.GetAsync(_cep, _cacheCts.Token) ?? TransportHelpers.FromResult<Endereco?>(null);
        }

        private static bool Volatile0(ref int value) => Interlocked.CompareExchange(ref value, 0, 0) != 0;

        private static Endereco? Hit(Task<Endereco?> read)
        {
            if (read.Status != TaskStatus.RanToCompletion)
            {
                _ = read.Exception; // observa a falha para não virar UnobservedTaskException
                return null;
            }
            return read.Result?.Clone();
        }

        /// <param name="read">A leitura concluída, ou null em timeout/cancelamento.</param>
        /// <param name="userCanceled">Disparado pelo token do chamador.</param>
        private void Decide(Task<Endereco?>? read, bool userCanceled)
        {
            var hit = read != null ? Hit(read) : null; // sempre observa a leitura, mesmo se outro evento já decidiu
            if (Interlocked.Exchange(ref _decided, 1) != 0)
            {
                if (read != null) _cacheCts.Dispose(); // leitura terminou depois do timeout/cancelamento
                return;
            }

            _timer?.Dispose();
            _registration.Dispose();
            if (read == null)
            {
                // Avisa o cache fora desta thread: callbacks lentos do cache não seguram a consulta.
                ThreadPool.QueueUserWorkItem(s =>
                {
                    try { ((CancellationTokenSource)s!).Cancel(); }
                    catch { /* exceções de callbacks do cache não afetam a consulta */ }
                }, _cacheCts);
            }
            else
            {
                _cacheCts.Dispose();
            }

            if (userCanceled || _userToken.IsCancellationRequested)
            {
                _completion.TrySetCanceled();
                return;
            }

            if (hit != null)
            {
                _completion.TrySetResult(CepResult.FromCacheHit(_cep, hit));
                return;
            }

            try
            {
                _client.LookupNetwork(_cep, _userToken).ContinueWith(t =>
                {
                    if (t.IsCanceled) _completion.TrySetCanceled();
                    else if (t.IsFaulted) _completion.TrySetException(t.Exception!.InnerExceptions);
                    else _completion.TrySetResult(t.Result);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                _completion.TrySetException(ex);
            }
        }
    }
}