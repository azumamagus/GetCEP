using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Internal;
using GetCEP.Providers;

namespace GetCEP.Tests
{
    /// <summary>Transporte falso: responde por host, com atraso opcional, respeitando cancelamento.</summary>
    internal sealed class FakeTransport : IHttpTransport
    {
        private readonly Dictionary<string, Func<CepProviderRequest, CancellationToken, Task<CepHttpResponse>>> _routes =
            new Dictionary<string, Func<CepProviderRequest, CancellationToken, Task<CepHttpResponse>>>(StringComparer.OrdinalIgnoreCase);

        public ConcurrentQueue<string> Calls { get; } = new ConcurrentQueue<string>();
        public ConcurrentQueue<string> Canceled { get; } = new ConcurrentQueue<string>();

        public FakeTransport Respond(string host, int status, string body, int delayMs = 0, TimeSpan? retryAfter = null)
        {
            _routes[host] = async (req, ct) =>
            {
                if (delayMs > 0)
                {
                    try
                    {
                        await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        Canceled.Enqueue(host);
                        throw;
                    }
                }
                return new CepHttpResponse(status, body, retryAfter);
            };
            return this;
        }

        public FakeTransport Throw(string host, Exception exception)
        {
            _routes[host] = (req, ct) => TransportHelpers.FromException<CepHttpResponse>(exception);
            return this;
        }

        public Task<CepHttpResponse> SendAsync(CepProviderRequest request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            var host = request.Uri.Host;
            Calls.Enqueue(host);
            if (!_routes.TryGetValue(host, out var route))
                return TransportHelpers.FromException<CepHttpResponse>(new InvalidOperationException("Rota não configurada: " + host));
            return route(request, cancellationToken);
        }

        public void Dispose()
        {
        }
    }

    internal static class Hosts
    {
        public const string ViaCep = "viacep.com.br";
        public const string BrasilApi = "brasilapi.com.br";
        public const string Awesome = "cep.awesomeapi.com.br";
        public const string OpenCep = "opencep.com";
    }

    internal static class Bodies
    {
        public const string ViaCepSe = "{\"cep\":\"01001-000\",\"logradouro\":\"Praça da Sé\",\"complemento\":\"lado ímpar\",\"unidade\":\"\",\"bairro\":\"Sé\",\"localidade\":\"São Paulo\",\"uf\":\"SP\",\"estado\":\"São Paulo\",\"regiao\":\"Sudeste\",\"ibge\":\"3550308\",\"gia\":\"1004\",\"ddd\":\"11\",\"siafi\":\"7107\"}";
        public const string ViaCepNotFound = "{\n  \"erro\": \"true\"\n}";
        public const string BrasilApiSe = "{\"cep\":\"01001000\",\"state\":\"SP\",\"city\":\"São Paulo\",\"neighborhood\":\"Sé\",\"street\":\"Praça da Sé\",\"service\":\"open-cep\",\"ibge\":{\"city\":\"3550308\",\"state\":\"35\"},\"timezoneName\":\"America/Sao_Paulo\",\"location\":{\"type\":\"Point\",\"coordinates\":{\"longitude\":\"-46.63611\",\"latitude\":\"-23.5475\"}}}";
        public const string BrasilApiNotFound = "{\"name\":\"CepPromiseError\",\"message\":\"Todos os serviços de CEP retornaram erro.\",\"type\":\"service_error\",\"errors\":[{\"name\":\"ServiceError\",\"message\":\"CEP INVÁLIDO\",\"service\":\"correios\"}]}";
        public const string AwesomeSe = "{\"cep\":\"01001000\",\"address_type\":\"Praça\",\"address_name\":\"da Sé\",\"address\":\"Praça da Sé\",\"state\":\"SP\",\"district\":\"Sé\",\"lat\":\"-23.5500806\",\"lng\":\"-46.6340827\",\"city\":\"São Paulo\",\"city_ibge\":\"3550308\",\"ddd\":\"11\"}";
        public const string AwesomeNotFound = "{\"code\":\"not_found\",\"message\":\"O CEP 00000000 nao foi encontrado\"}";
        public const string OpenCepSe = "{\"cep\":\"01001-000\",\"logradouro\":\"Praça da Sé\",\"complemento\":\"lado ímpar\",\"unidade\":\"\",\"bairro\":\"Sé\",\"localidade\":\"São Paulo\",\"uf\":\"SP\",\"ibge\":\"3550308\"}";
        public const string OpenCepNotFound = "{\n  \"error\": true\n}";
        public const string RepublicaSe = "{\"resultado\":\"1\",\"resultado_txt\":\"sucesso - cep completo\",\"uf\":\"SP\",\"cidade\":\"S\\u00e3o Paulo\",\"bairro\":\"S\\u00e9\",\"tipo_logradouro\":\"Pra\\u00e7a\",\"logradouro\":\"da S\\u00e9\"}";
        public const string RepublicaNotFound = "{\"debug\":\" - nao encontrado via search_db cep unico - \",\"resultado\":\"0\",\"resultado_txt\":\"sucesso - cep n\\u00e3o encontrado\",\"uf\":\"\",\"cidade\":\"\",\"bairro\":\"\",\"tipo_logradouro\":\"\",\"logradouro\":\"\"}";
        public const string CepAbertoSe = "{\"altitude\":760.0,\"cep\":\"01001000\",\"latitude\":\"-23.5479099981\",\"longitude\":\"-46.636\",\"logradouro\":\"Praça da Sé\",\"bairro\":\"Sé\",\"complemento\":\"- lado ímpar\",\"cidade\":{\"ddd\":11,\"ibge\":\"3550308\",\"nome\":\"São Paulo\"},\"estado\":{\"sigla\":\"SP\"}}";
    }
}
