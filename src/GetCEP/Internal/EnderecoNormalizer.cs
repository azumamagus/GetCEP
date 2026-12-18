using System;
using System.Collections.Generic;

namespace GetCEP.Internal
{
    /// <summary>Padroniza o endereço retornado por qualquer provedor.</summary>
    internal static class EnderecoNormalizer
    {
        private sealed class UfInfo
        {
            public UfInfo(string nome, string regiao, string codigoIbge)
            {
                Nome = nome;
                Regiao = regiao;
                CodigoIbge = codigoIbge;
            }

            public string Nome { get; }
            public string Regiao { get; }
            public string CodigoIbge { get; }
        }

        private static readonly Dictionary<string, UfInfo> Ufs = new Dictionary<string, UfInfo>(StringComparer.Ordinal)
        {
            ["AC"] = new UfInfo("Acre", "Norte", "12"),
            ["AL"] = new UfInfo("Alagoas", "Nordeste", "27"),
            ["AP"] = new UfInfo("Amapá", "Norte", "16"),
            ["AM"] = new UfInfo("Amazonas", "Norte", "13"),
            ["BA"] = new UfInfo("Bahia", "Nordeste", "29"),
            ["CE"] = new UfInfo("Ceará", "Nordeste", "23"),
            ["DF"] = new UfInfo("Distrito Federal", "Centro-Oeste", "53"),
            ["ES"] = new UfInfo("Espírito Santo", "Sudeste", "32"),
            ["GO"] = new UfInfo("Goiás", "Centro-Oeste", "52"),
            ["MA"] = new UfInfo("Maranhão", "Nordeste", "21"),
            ["MT"] = new UfInfo("Mato Grosso", "Centro-Oeste", "51"),
            ["MS"] = new UfInfo("Mato Grosso do Sul", "Centro-Oeste", "50"),
            ["MG"] = new UfInfo("Minas Gerais", "Sudeste", "31"),
            ["PA"] = new UfInfo("Pará", "Norte", "15"),
            ["PB"] = new UfInfo("Paraíba", "Nordeste", "25"),
            ["PR"] = new UfInfo("Paraná", "Sul", "41"),
            ["PE"] = new UfInfo("Pernambuco", "Nordeste", "26"),
            ["PI"] = new UfInfo("Piauí", "Nordeste", "22"),
            ["RJ"] = new UfInfo("Rio de Janeiro", "Sudeste", "33"),
            ["RN"] = new UfInfo("Rio Grande do Norte", "Nordeste", "24"),
            ["RS"] = new UfInfo("Rio Grande do Sul", "Sul", "43"),
            ["RO"] = new UfInfo("Rondônia", "Norte", "11"),
            ["RR"] = new UfInfo("Roraima", "Norte", "14"),
            ["SC"] = new UfInfo("Santa Catarina", "Sul", "42"),
            ["SP"] = new UfInfo("São Paulo", "Sudeste", "35"),
            ["SE"] = new UfInfo("Sergipe", "Nordeste", "28"),
            ["TO"] = new UfInfo("Tocantins", "Norte", "17"),
        };

        private static readonly string[] TiposLogradouro =
        {
            "Rua", "Avenida", "Praça", "Travessa", "Alameda", "Estrada", "Rodovia", "Largo", "Viela",
            "Beco", "Ladeira", "Passagem", "Viaduto", "Servidão", "Quadra", "Via", "Rotatória"
        };

        public static void Apply(Endereco e, string cep, string provider)
        {
            e.Cep = cep;
            e.Provedor = provider;
            e.Logradouro = Clean(e.Logradouro);
            e.Complemento = Clean(e.Complemento);
            e.Bairro = Clean(e.Bairro);
            e.Municipio = Clean(e.Municipio);
            e.Uf = Clean(e.Uf).ToUpperInvariant();
            e.Estado = Clean(e.Estado);
            e.Regiao = Clean(e.Regiao);
            e.CodigoIbge = Clean(e.CodigoIbge);
            e.CodigoIbgeUf = Clean(e.CodigoIbgeUf);
            e.Ddd = Clean(e.Ddd);
            e.TipoLogradouro = Clean(e.TipoLogradouro);

            if (Ufs.TryGetValue(e.Uf, out var uf))
            {
                if (e.Estado.Length == 0) e.Estado = uf.Nome;
                if (e.Regiao.Length == 0) e.Regiao = uf.Regiao;
                if (e.CodigoIbgeUf.Length == 0) e.CodigoIbgeUf = uf.CodigoIbge;
            }

            if (e.CodigoIbgeUf.Length == 0 && e.CodigoIbge.Length == 7)
                e.CodigoIbgeUf = e.CodigoIbge.Substring(0, 2);

            if (e.TipoLogradouro.Length == 0 && e.Logradouro.Length > 0)
                e.TipoLogradouro = DetectTipo(e.Logradouro);

            if (e.Latitude.HasValue && (double.IsNaN(e.Latitude.Value) || e.Latitude.Value == 0)) e.Latitude = null;
            if (e.Longitude.HasValue && (double.IsNaN(e.Longitude.Value) || e.Longitude.Value == 0)) e.Longitude = null;
        }

        private static string Clean(string? value) => string.IsNullOrEmpty(value) ? string.Empty : value!.Trim();

        private static string DetectTipo(string logradouro)
        {
            var space = logradouro.IndexOf(' ');
            if (space <= 0) return string.Empty;

            foreach (var tipo in TiposLogradouro)
            {
                if (tipo.Length == space && string.Compare(logradouro, 0, tipo, 0, space, StringComparison.OrdinalIgnoreCase) == 0)
                    return tipo;
            }
            return string.Empty;
        }
    }
}
