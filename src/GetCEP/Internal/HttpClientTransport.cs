#if !NETFRAMEWORK
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Providers;

namespace GetCEP.Internal
{
    /// <summary>Transporte baseado em HttpClient (netstandard2.0 e .NET moderno).</summary>
    internal sealed class HttpClientTransport : IHttpTransport
    {
        private static readonly Lazy<HttpClient> SharedClient = new Lazy<HttpClient>(() => new HttpClient(CreateHandler(null))
        {
            Timeout = Timeout.InfiniteTimeSpan
        });

#if NET5_0_OR_GREATER
        private static readonly bool IsBrowser = OperatingSystem.IsBrowser(); // o navegador não permite definir User-Agent
#else
        private const bool IsBrowser = false;
#endif

        private readonly HttpClient _client;
        private readonly bool _ownsClient;
        private readonly string _userAgent;

        public HttpClientTransport(HttpClient? client, IWebProxy? proxy, string userAgent)
        {
            _userAgent = userAgent;
            if (client != null)
            {
                _client = client;
            }
            else if (proxy != null)
            {
                _client = new HttpClient(CreateHandler(proxy)) { Timeout = Timeout.InfiniteTimeSpan };
                _ownsClient = true;
            }
            else
            {
                _client = SharedClient.Value;
            }
        }

        private static HttpMessageHandler CreateHandler(IWebProxy? proxy)
        {
#if NET5_0_OR_GREATER
            // Em Android/iOS/Mac Catalyst/tvOS o HttpClientHandler é redirecionado para a pilha nativa do sistema
            // (AndroidMessageHandler/NSUrlSessionHandler): respeita proxy/VPN do aparelho, certificados do sistema e troca
            // Wi-Fi <-> dados móveis. No navegador (Blazor WASM) SocketsHttpHandler nem existe.
            if (IsMobileOrBrowser())
                return CreateClientHandler(proxy);

            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5), // respeita mudanças de DNS
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
                ConnectTimeout = TimeSpan.FromSeconds(10)
            };
            if (proxy != null)
            {
                handler.Proxy = proxy;
                handler.UseProxy = true;
            }
            return handler;
#else
            return CreateClientHandler(proxy);
#endif
        }

        private static HttpClientHandler CreateClientHandler(IWebProxy? proxy)
        {
            var handler = new HttpClientHandler();
            if (handler.SupportsAutomaticDecompression)
                handler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            if (proxy != null && handler.SupportsProxy)
            {
                handler.Proxy = proxy;
                handler.UseProxy = true;
            }
            return handler;
        }

#if NET5_0_OR_GREATER
        private static bool IsMobileOrBrowser() =>
            OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsMacCatalyst() ||
            OperatingSystem.IsTvOS() || OperatingSystem.IsBrowser();
#endif

        public async Task<CepHttpResponse> SendAsync(CepProviderRequest request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (var message = new HttpRequestMessage(HttpMethod.Get, request.Uri))
            {
                cts.CancelAfter(timeout);
                message.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (_client.DefaultRequestHeaders.UserAgent.Count == 0 && !IsBrowser)
                    message.Headers.TryAddWithoutValidation("User-Agent", _userAgent);

                if (request.HasHeaders)
                {
                    foreach (var header in request.Headers)
                        message.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                try
                {
#if NET5_0_OR_GREATER
                    using (var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                    {
                        var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
#else
                    using (var response = await _client.SendAsync(message, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false))
                    {
                        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
#endif
                        var body = TransportHelpers.Decode(bytes, bytes.Length, response.Content.Headers.ContentType?.CharSet);
                        return new CepHttpResponse((int)response.StatusCode, body, GetRetryAfter(response));
                    }
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"Tempo limite de {(int)timeout.TotalMilliseconds} ms excedido.", ex);
                }
            }
        }

        private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
        {
            var retry = response.Headers.RetryAfter;
            if (retry == null) return null;
            if (retry.Delta.HasValue) return retry.Delta;
            if (retry.Date.HasValue)
            {
                var delta = retry.Date.Value - DateTimeOffset.UtcNow;
                return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
            }
            return null;
        }

        public void Dispose()
        {
            if (_ownsClient) _client.Dispose();
        }
    }
}
#endif
