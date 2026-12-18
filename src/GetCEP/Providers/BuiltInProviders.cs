using System;

namespace GetCEP.Providers
{
    /// <summary>ViaCEP - https://viacep.com.br (gratuito, sem chave).</summary>
    public sealed class ViaCepProvider : CepProvider
    {
        /// <inheritdoc/>
        public override string Name => "ViaCEP";

        /// <inheritdoc/>
        public override CepProviderRequest CreateRequest(string cep) =>
            new CepProviderRequest("https://viacep.com.br/ws/" + cep + "/json/");

        /// <inheritdoc/>
        public override CepProviderResult Parse(string cep, CepHttpResponse response)
        {
            if (response.StatusCode == 400 || response.StatusCode == 404) return CepProviderResult.NotFound();
            if (!response.IsSuccessStatusCode) return UnexpectedStatus(response);

            var j = response.Json;
            // {"erro": true} (antigo) ou {"erro": "true"} (atual)
            if (j.TryGetValue("erro", out var erro) && !string.Equals(erro, "false", StringComparison.OrdinalIgnoreCase))
                return CepProviderResult.NotFound();

            return CepProviderResult.Found(new Endereco
            {
                Logradouro = j.Get("logradouro"),
                Complemento = j.Get("complemento"),
                Bairro = j.Get("bairro"),
                Municipio = j.Get("localidade"),
                Uf = j.Get("uf"),
                Estado = j.Get("estado"),
                Regiao = j.Get("regiao"),
                CodigoIbge = j.Get("ibge"),
                Ddd = j.Get("ddd")
            });
        }
    }

    /// <summary>BrasilAPI v2 - https://brasilapi.com.br (gratuito, sem chave, com coordenadas).</summary>
    public sealed class BrasilApiProvider : CepProvider
    {
        /// <inheritdoc/>
        public override string Name => "BrasilAPI";

        /// <inheritdoc/>
        public override CepProviderRequest CreateRequest(string cep) =>
            new CepProviderRequest("https://brasilapi.com.br/api/cep/v2/" + cep);

        /// <inheritdoc/>
        public override CepProviderResult Parse(string cep, CepHttpResponse response)
        {
            if (response.StatusCode == 404 || response.StatusCode == 400) return CepProviderResult.NotFound();
            if (!response.IsSuccessStatusCode) return UnexpectedStatus(response);

            var j = response.Json;
            if (!j.Contains("cep")) return CepProviderResult.NotFound();

            return CepProviderResult.Found(new Endereco
            {
                Logradouro = j.Get("street"),
                Bairro = j.Get("neighborhood"),
                Municipio = j.Get("city"),
                Uf = j.Get("state"),
                CodigoIbge = j.Get("ibge.city"),
                CodigoIbgeUf = j.Get("ibge.state"),
                Latitude = j.GetDouble("location.coordinates.latitude"),
                Longitude = j.GetDouble("location.coordinates.longitude")
            });
        }
    }

    /// <summary>AwesomeAPI - https://cep.awesomeapi.com.br (gratuito, sem chave, com coordenadas).</summary>
    public sealed class AwesomeApiProvider : CepProvider
    {
        /// <inheritdoc/>
        public override string Name => "AwesomeAPI";

        /// <inheritdoc/>
        public override CepProviderRequest CreateRequest(string cep) =>
            new CepProviderRequest("https://cep.awesomeapi.com.br/json/" + cep);

        /// <inheritdoc/>
        public override CepProviderResult Parse(string cep, CepHttpResponse response)
        {
            if (response.StatusCode == 404 || response.StatusCode == 400) return CepProviderResult.NotFound();
            if (!response.IsSuccessStatusCode) return UnexpectedStatus(response);

            var j = response.Json;
            if (!j.Contains("cep")) return CepProviderResult.NotFound();

            return CepProviderResult.Found(new Endereco
            {
                TipoLogradouro = j.Get("address_type"),
                Logradouro = j.Get("address"),
                Bairro = j.Get("district"),
                Municipio = j.Get("city"),
                Uf = j.Get("state"),
                CodigoIbge = j.Get("city_ibge"),
                Ddd = j.Get("ddd"),
                Latitude = j.GetDouble("lat"),
                Longitude = j.GetDouble("lng")
            });
        }
    }

    /// <summary>OpenCEP - https://opencep.com (gratuito, sem chave).</summary>
    public sealed class OpenCepProvider : CepProvider
    {
        /// <inheritdoc/>
        public override string Name => "OpenCEP";

        /// <inheritdoc/>
        public override CepProviderRequest CreateRequest(string cep) =>
            new CepProviderRequest("https://opencep.com/v1/" + cep);

        /// <inheritdoc/>
        public override CepProviderResult Parse(string cep, CepHttpResponse response)
        {
            if (response.StatusCode == 404 || response.StatusCode == 400) return CepProviderResult.NotFound();
            if (!response.IsSuccessStatusCode) return UnexpectedStatus(response);

            var j = response.Json;
            if (j.Contains("error") || !j.Contains("cep")) return CepProviderResult.NotFound();

            return CepProviderResult.Found(new Endereco
            {
                Logradouro = j.Get("logradouro"),
                Complemento = j.Get("complemento"),
                Bairro = j.Get("bairro"),
                Municipio = j.Get("localidade"),
                Uf = j.Get("uf"),
                Estado = j.Get("estado"),
                Regiao = j.Get("regiao"),
                CodigoIbge = j.Get("ibge")
            });
        }
    }

    /// <summary>
    /// República Virtual - http://cep.republicavirtual.com.br (gratuito, sem chave).
    /// Atenção: só funciona via HTTP (sem TLS) e é instável. Não faz parte da lista padrão.
    /// </summary>
    public sealed class RepublicaVirtualProvider : CepProvider
    {
        /// <inheritdoc/>
        public override string Name => "RepublicaVirtual";

        /// <inheritdoc/>
        public override CepProviderRequest CreateRequest(string cep) =>
            new CepProviderRequest("http://cep.republicavirtual.com.br/web_cep.php?formato=json&cep=" + cep);

        /// <inheritdoc/>
        public override CepProviderResult Parse(string cep, CepHttpResponse response)
        {
            if (response.StatusCode == 404) return CepProviderResult.NotFound();
            if (!response.IsSuccessStatusCode) return UnexpectedStatus(response);

            var j = response.Json;
            switch (j.Get("resultado"))
            {
                case "1": // CEP completo
                case "2": // CEP único de cidade (sem logradouro)
                    var tipo = j.Get("tipo_logradouro").Trim();
                    var nome = j.Get("logradouro").Trim();
                    return CepProviderResult.Found(new Endereco
                    {
                        TipoLogradouro = tipo,
                        Logradouro = tipo.Length > 0 && nome.Length > 0 ? tipo + " " + nome : nome,
                        Bairro = j.Get("bairro"),
                        Municipio = j.Get("cidade"),
                        Uf = j.Get("uf")
                    });
                case "0":
                    return CepProviderResult.NotFound();
                default:
                    return CepProviderResult.Error(j.Get("resultado_txt").Length > 0 ? j.Get("resultado_txt") : "Resposta inesperada.");
            }
        }
    }

    /// <summary>
    /// CEP Aberto - https://www.cepaberto.com (gratuito com cadastro; exige token).
    /// Limite do serviço: 1 requisição/segundo. Não faz parte da lista padrão.
    /// </summary>
    public sealed class CepAbertoProvider : CepProvider
    {
        private readonly string _authorization;

        /// <summary>Cria o provedor com o token obtido em https://www.cepaberto.com/api_key.</summary>
        public CepAbertoProvider(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) throw new ArgumentException("Token do CEP Aberto é obrigatório.", nameof(token));
            _authorization = "Token token=" + token.Trim();
        }

        /// <inheritdoc/>
        public override string Name => "CepAberto";

        /// <inheritdoc/>
        public override CepProviderRequest CreateRequest(string cep)
        {
            var request = new CepProviderRequest("https://www.cepaberto.com/api/v3/cep?cep=" + cep);
            request.Headers["Authorization"] = _authorization;
            return request;
        }

        /// <inheritdoc/>
        public override CepProviderResult Parse(string cep, CepHttpResponse response)
        {
            if (response.StatusCode == 401 || response.StatusCode == 403) return CepProviderResult.Error("Token do CEP Aberto inválido ou ausente.");
            if (response.StatusCode == 404) return CepProviderResult.NotFound();
            if (!response.IsSuccessStatusCode) return UnexpectedStatus(response);

            var j = response.Json;
            if (!j.Contains("cep")) return CepProviderResult.NotFound(); // não encontrado = {}

            return CepProviderResult.Found(new Endereco
            {
                Logradouro = j.Get("logradouro"),
                Complemento = j.Get("complemento").TrimStart('-', ' '),
                Bairro = j.Get("bairro"),
                Municipio = j.Get("cidade.nome"),
                Uf = j.Get("estado.sigla"),
                CodigoIbge = j.Get("cidade.ibge"),
                Ddd = j.Get("cidade.ddd"),
                Latitude = j.GetDouble("latitude"),
                Longitude = j.GetDouble("longitude")
            });
        }
    }
}
