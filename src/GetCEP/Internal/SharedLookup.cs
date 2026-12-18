using System.Threading;
using System.Threading.Tasks;

namespace GetCEP.Internal
{
    /// <summary>
    /// Uma consulta em andamento compartilhada por todos que pedirem o mesmo CEP ao mesmo tempo (single-flight).
    /// Evita requisições duplicadas quando a UI dispara a mesma busca várias vezes (TextChanged, perda de foco, validação...).
    /// </summary>
    internal sealed class SharedLookup
    {
        private readonly CepClient _client;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TaskCompletionSource<CepResult> _completion = new TaskCompletionSource<CepResult>();

        public SharedLookup(CepClient client, string cep)
        {
            _client = client;
            Cep = cep;
        }

        public string Cep { get; }

        /// <summary>Chamadores ativos. Protegido pelo lock do <see cref="CepClient"/>.</summary>
        public int Waiters { get; set; }

        public void Start(ProviderSlot[] order, CepLookupStrategy strategy)
        {
            _client.Run(Cep, order, strategy, true, _cts.Token).ContinueWith(
                t =>
                {
                    _client.CompleteShared(this);
                    if (t.IsCanceled) _completion.TrySetCanceled();
                    else if (t.IsFaulted) _completion.TrySetException(t.Exception!.InnerExceptions);
                    else _completion.TrySetResult(t.Result);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        public Task<CepResult> Attach(CancellationToken cancellationToken)
        {
            var waiter = new Waiter(this);
            if (cancellationToken.CanBeCanceled)
                waiter.SetRegistration(cancellationToken.Register(waiter.OnCanceled));

            _completion.Task.ContinueWith(
                waiter.OnCompleted,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return waiter.Task;
        }

        public void Cancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch (System.AggregateException)
            {
            }
        }

        private sealed class Waiter
        {
            private readonly SharedLookup _owner;
            private readonly TaskCompletionSource<CepResult> _tcs = new TaskCompletionSource<CepResult>();
            private readonly object _gate = new object();
            private CancellationTokenRegistration _registration;
            private bool _finished;

            public Waiter(SharedLookup owner)
            {
                _owner = owner;
            }

            public Task<CepResult> Task => _tcs.Task;

            public void SetRegistration(CancellationTokenRegistration registration)
            {
                lock (_gate)
                {
                    if (!_finished)
                    {
                        _registration = registration;
                        return;
                    }
                }
                registration.Dispose();
            }

            public void OnCanceled()
            {
                if (_tcs.TrySetCanceled()) _owner._client.LeaveShared(_owner);
            }

            public void OnCompleted(Task<CepResult> shared)
            {
                CancellationTokenRegistration registration;
                lock (_gate)
                {
                    _finished = true;
                    registration = _registration;
                }
                registration.Dispose();

                if (shared.IsCanceled) _tcs.TrySetCanceled();
                else if (shared.IsFaulted) _tcs.TrySetException(shared.Exception!.InnerExceptions);
                else _tcs.TrySetResult(shared.Result.WithClonedData());
            }
        }
    }
}
