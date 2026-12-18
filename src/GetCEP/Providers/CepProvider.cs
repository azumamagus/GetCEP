using System;
using System.Collections.Generic;
using System.Globalization;

namespace GetCEP.Providers
{
    /// <summary>
    /// Base para provedores de CEP. Um provedor não faz I/O: ele apenas descreve a requisição
    /// (<see cref="CreateRequest"/>) e interpreta a resposta (<see cref="Parse"/>).
    /// O transporte HTTP, timeouts, fallback, cache e circuit breaker ficam a cargo do <see cref="CepClient"/>.
    /// Implementações devem ser sem estado e thread-safe.
    /// </summary>
    public abstract class CepProvider
    {
        /// <summary>Nome único do provedor.</summary>
        public abstract string Name { get; }

        /// <summary>Monta a requisição para o CEP (já normalizado com 8 dígitos).</summary>
        public abstract CepProviderRequest CreateRequest(string cep);

        /// <summary>
        /// Interpreta a resposta HTTP. Respostas 429 e 5xx são tratadas pelo cliente e não chegam aqui.
        /// Os campos do <see cref="Endereco"/> retornado são padronizados automaticamente
        /// (trim, UF maiúscula, estado/região/IBGE da UF, tipo de logradouro).
        /// </summary>
        public abstract CepProviderResult Parse(string cep, CepHttpResponse response);

        /// <inheritdoc/>
        public override string ToString() => Name;

        /// <summary>Converte texto numérico (cultura invariante) em <see cref="double"/>.</summary>
        protected static double? ParseDouble(string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : (double?)null;
        }

        /// <summary>Resultado padrão para status HTTP não esperados.</summary>
        protected static CepProviderResult UnexpectedStatus(CepHttpResponse response) =>
            CepProviderResult.Error($"HTTP {response.StatusCode} inesperado.");
    }

    /// <summary>Requisição HTTP GET a ser feita para um provedor.</summary>
    public sealed class CepProviderRequest
    {
        private Dictionary<string, string>? _headers;

        /// <summary>Cria a requisição.</summary>
        public CepProviderRequest(Uri uri)
        {
            Uri = uri ?? throw new ArgumentNullException(nameof(uri));
        }

        /// <summary>Cria a requisição a partir de uma URL absoluta.</summary>
        public CepProviderRequest(string url) : this(new Uri(url, UriKind.Absolute))
        {
        }

        /// <summary>URL da requisição.</summary>
        public Uri Uri { get; }

        /// <summary>Cabeçalhos adicionais (ex.: Authorization).</summary>
        public IDictionary<string, string> Headers => _headers ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal bool HasHeaders => _headers != null && _headers.Count > 0;
    }

    /// <summary>Resposta HTTP recebida de um provedor.</summary>
    public sealed class CepHttpResponse
    {
        private JsonFields? _json;

        /// <summary>Cria a resposta (útil para testes de provedores customizados).</summary>
        public CepHttpResponse(int statusCode, string body, TimeSpan? retryAfter = null)
        {
            StatusCode = statusCode;
            Body = body ?? string.Empty;
            RetryAfter = retryAfter;
        }

        /// <summary>Código de status HTTP.</summary>
        public int StatusCode { get; }

        /// <summary>Corpo da resposta já decodificado.</summary>
        public string Body { get; }

        /// <summary>Valor do cabeçalho Retry-After, quando presente.</summary>
        public TimeSpan? RetryAfter { get; }

        /// <summary>Indica status 2xx.</summary>
        public bool IsSuccessStatusCode => StatusCode >= 200 && StatusCode <= 299;

        /// <summary>Corpo interpretado como JSON (lido uma única vez, sob demanda).</summary>
        /// <exception cref="FormatException">O corpo não é JSON válido.</exception>
        public JsonFields Json => _json ??= JsonFields.Parse(Body);
    }

    /// <summary>Tipo de resultado retornado por um provedor.</summary>
    public enum CepProviderResultKind
    {
        /// <summary>Endereço encontrado.</summary>
        Found,

        /// <summary>CEP inexistente para o provedor.</summary>
        NotFound,

        /// <summary>Erro do provedor.</summary>
        Error
    }

    /// <summary>Resultado da interpretação da resposta de um provedor.</summary>
    public sealed class CepProviderResult
    {
        private static readonly CepProviderResult NotFoundInstance = new CepProviderResult(CepProviderResultKind.NotFound, null, null);

        private CepProviderResult(CepProviderResultKind kind, Endereco? endereco, string? errorMessage)
        {
            Kind = kind;
            Endereco = endereco;
            ErrorMessage = errorMessage;
        }

        /// <summary>Tipo do resultado.</summary>
        public CepProviderResultKind Kind { get; }

        /// <summary>Endereço (quando <see cref="Kind"/> é <see cref="CepProviderResultKind.Found"/>).</summary>
        public Endereco? Endereco { get; }

        /// <summary>Mensagem de erro (quando <see cref="Kind"/> é <see cref="CepProviderResultKind.Error"/>).</summary>
        public string? ErrorMessage { get; }

        /// <summary>Endereço encontrado.</summary>
        public static CepProviderResult Found(Endereco endereco) =>
            new CepProviderResult(CepProviderResultKind.Found, endereco ?? throw new ArgumentNullException(nameof(endereco)), null);

        /// <summary>CEP não encontrado.</summary>
        public static CepProviderResult NotFound() => NotFoundInstance;

        /// <summary>Erro do provedor (o cliente tentará o próximo).</summary>
        public static CepProviderResult Error(string message) => new CepProviderResult(CepProviderResultKind.Error, null, message);
    }
}
