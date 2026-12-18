using System.Collections.Generic;
using GetCEP.Internal;
using GetCEP.Providers;
using Xunit;

namespace GetCEP.Tests
{
    public class ProviderParsingTests
    {
        public static IEnumerable<object[]> FoundCases()
        {
            yield return new object[] { CepProviders.ViaCep, 200, Bodies.ViaCepSe, true };
            yield return new object[] { CepProviders.BrasilApi, 200, Bodies.BrasilApiSe, false };
            yield return new object[] { CepProviders.AwesomeApi, 200, Bodies.AwesomeSe, false };
            yield return new object[] { CepProviders.OpenCep, 200, Bodies.OpenCepSe, true };
            yield return new object[] { CepProviders.RepublicaVirtual, 200, Bodies.RepublicaSe, false };
            yield return new object[] { CepProviders.CepAberto("t"), 200, Bodies.CepAbertoSe, true };
        }

        [Theory]
        [MemberData(nameof(FoundCases))]
        public void Parse_Found_ProducesStandardizedAddress(CepProvider provider, int status, string body, bool hasComplemento)
        {
            var result = provider.Parse("01001000", new CepHttpResponse(status, body));

            Assert.Equal(CepProviderResultKind.Found, result.Kind);
            var e = result.Endereco!;
            EnderecoNormalizer.Apply(e, "01001000", provider.Name);

            Assert.Equal("01001000", e.Cep);
            Assert.Equal("01001-000", e.CepFormatado);
            Assert.Equal("Praça da Sé", e.Logradouro);
            Assert.Equal("Praça", e.TipoLogradouro);
            Assert.Equal("Sé", e.Bairro);
            Assert.Equal("São Paulo", e.Municipio);
            Assert.Equal("SP", e.Uf);
            Assert.Equal("São Paulo", e.Estado);
            Assert.Equal("Sudeste", e.Regiao);
            Assert.Equal("35", e.CodigoIbgeUf);
            Assert.Equal(provider.Name, e.Provedor);
            Assert.Equal(hasComplemento ? "lado ímpar" : string.Empty, e.Complemento);
        }

        [Fact]
        public void Parse_ExtractsCoordinatesAndIbge()
        {
            var e = CepProviders.BrasilApi.Parse("01001000", new CepHttpResponse(200, Bodies.BrasilApiSe)).Endereco!;
            Assert.Equal(-23.5475, e.Latitude);
            Assert.Equal(-46.63611, e.Longitude);
            Assert.Equal("3550308", e.CodigoIbge);
        }

        public static IEnumerable<object[]> NotFoundCases()
        {
            yield return new object[] { CepProviders.ViaCep, 200, Bodies.ViaCepNotFound };
            yield return new object[] { CepProviders.ViaCep, 200, "{\"erro\": true}" };
            yield return new object[] { CepProviders.BrasilApi, 404, Bodies.BrasilApiNotFound };
            yield return new object[] { CepProviders.AwesomeApi, 404, Bodies.AwesomeNotFound };
            yield return new object[] { CepProviders.OpenCep, 404, Bodies.OpenCepNotFound };
            yield return new object[] { CepProviders.RepublicaVirtual, 200, Bodies.RepublicaNotFound };
            yield return new object[] { CepProviders.CepAberto("t"), 200, "{}" };
        }

        [Theory]
        [MemberData(nameof(NotFoundCases))]
        public void Parse_NotFound(CepProvider provider, int status, string body)
        {
            Assert.Equal(CepProviderResultKind.NotFound, provider.Parse("00000000", new CepHttpResponse(status, body)).Kind);
        }

        [Fact]
        public void CepAberto_SendsTokenAndReportsAuthError()
        {
            var provider = CepProviders.CepAberto("abc");
            Assert.Equal("Token token=abc", provider.CreateRequest("01001000").Headers["Authorization"]);
            Assert.Equal(CepProviderResultKind.Error, provider.Parse("01001000", new CepHttpResponse(401, "HTTP Token: Access denied.")).Kind);
        }
    }
}
