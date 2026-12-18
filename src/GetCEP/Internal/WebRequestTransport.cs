#if NETFRAMEWORK
using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Providers;

namespace GetCEP.Internal
{
    /// <summary>
    /// Transporte para .NET Framework usando HttpWebRequest assíncrono (APM).
    /// Evita o pacote System.Net.Http (e seus problemas de binding redirect) e funciona no 4.0.
    /// </summary>
    internal sealed class WebRequestTransport : IHttpTransport
    {
        private const int MaxBodyBytes = 1024 * 1024;
        private readonly string _userAgent;
        private readonly IWebProxy? _proxy;

        public WebRequestTransport(string userAgent, IWebProxy? proxy)
        {
            _userAgent = userAgent;
            _proxy = proxy;
        }

        public Task<CepHttpResponse> SendAsync(CepProviderRequest request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                var canceled = new TaskCompletionSource<CepHttpResponse>();
                canceled.SetCanceled();
                return canceled.Task;
            }

            HttpWebRequest http;
            try
            {
                http = (HttpWebRequest)WebRequest.Create(request.Uri);
                http.Method = "GET";
                http.Accept = "application/json";
                http.UserAgent = _userAgent;
                http.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                http.KeepAlive = true;
                http.AllowAutoRedirect = true;
                var ms = (int)Math.Min(int.MaxValue, Math.Max(1, timeout.TotalMilliseconds));
                http.Timeout = ms;
                http.ReadWriteTimeout = ms;
                if (_proxy != null) http.Proxy = _proxy;

                if (request.HasHeaders)
                {
                    foreach (var header in request.Headers)
                        http.Headers[header.Key] = header.Value;
                }

                var sp = http.ServicePoint;
                if (sp.ConnectionLimit < 16) sp.ConnectionLimit = 16;
                sp.Expect100Continue = false;
                sp.UseNagleAlgorithm = false;
            }
            catch (Exception ex)
            {
                return TransportHelpers.FromException<CepHttpResponse>(ex);
            }

            var state = new RequestState(http, timeout, cancellationToken);
            state.Start();
            return state.Task;
        }

        public void Dispose()
        {
        }

        private sealed class RequestState
        {
            private readonly HttpWebRequest _http;
            private readonly TimeSpan _timeout;
            private readonly CancellationToken _cancellationToken;
            private readonly TaskCompletionSource<CepHttpResponse> _tcs = new TaskCompletionSource<CepHttpResponse>();
            private CancellationTokenRegistration _registration;
            private Timer? _timer;
            private volatile bool _timedOut;
            private int _finished;

            public RequestState(HttpWebRequest http, TimeSpan timeout, CancellationToken cancellationToken)
            {
                _http = http;
                _timeout = timeout;
                _cancellationToken = cancellationToken;
            }

            public Task<CepHttpResponse> Task => _tcs.Task;

            public void Start()
            {
                try
                {
                    // BeginGetResponse ignora HttpWebRequest.Timeout: o timer aborta a requisição.
                    _timer = new Timer(s => ((RequestState)s!).OnTimeout(), this, _timeout, TransportHelpers.Infinite);
                    if (_cancellationToken.CanBeCanceled)
                        _registration = _cancellationToken.Register(s => ((RequestState)s!)._http.Abort(), this);

                    _http.BeginGetResponse(OnResponse, this);
                }
                catch (Exception ex)
                {
                    Finish(null, ex);
                }
            }

            private void OnTimeout()
            {
                _timedOut = true;
                _http.Abort();
            }

            private static void OnResponse(IAsyncResult ar)
            {
                var state = (RequestState)ar.AsyncState!;
                HttpWebResponse? response = null;
                try
                {
                    try
                    {
                        response = (HttpWebResponse)state._http.EndGetResponse(ar);
                    }
                    catch (WebException we) when (we.Response is HttpWebResponse errorResponse)
                    {
                        response = errorResponse; // 4xx/5xx também têm corpo útil
                    }

                    state.Finish(Read(response), null);
                }
                catch (Exception ex)
                {
                    state.Finish(null, ex);
                }
                finally
                {
                    response?.Close();
                }
            }

            private static CepHttpResponse Read(HttpWebResponse response)
            {
                byte[] buffer;
                int length;
                using (var stream = response.GetResponseStream())
                {
                    var capacity = response.ContentLength > 0 && response.ContentLength < MaxBodyBytes ? (int)response.ContentLength : 1024;
                    var ms = new MemoryStream(capacity);
                    if (stream != null)
                    {
                        var chunk = new byte[4096];
                        int read;
                        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                        {
                            if (ms.Length + read > MaxBodyBytes) throw new InvalidDataException("Resposta excede o tamanho máximo permitido.");
                            ms.Write(chunk, 0, read);
                        }
                    }
                    buffer = ms.GetBuffer();
                    length = (int)ms.Length;
                }

                var body = TransportHelpers.Decode(buffer, length, TransportHelpers.ExtractCharset(response.ContentType));
                var retryAfter = TransportHelpers.ParseRetryAfter(response.Headers["Retry-After"]);
                return new CepHttpResponse((int)response.StatusCode, body, retryAfter);
            }

            private void Finish(CepHttpResponse? response, Exception? error)
            {
                if (Interlocked.Exchange(ref _finished, 1) != 0) return;

                _timer?.Dispose();
                _registration.Dispose();

                if (response != null)
                {
                    _tcs.TrySetResult(response);
                }
                else if (_cancellationToken.IsCancellationRequested && !_timedOut)
                {
                    _tcs.TrySetCanceled();
                }
                else if (_timedOut || (error is WebException we && we.Status == WebExceptionStatus.Timeout))
                {
                    _tcs.TrySetException(new TimeoutException($"Tempo limite de {(int)_timeout.TotalMilliseconds} ms excedido.", error));
                }
                else
                {
                    _tcs.TrySetException(error ?? new InvalidOperationException("Falha desconhecida."));
                }
            }
        }
    }
}
#endif
