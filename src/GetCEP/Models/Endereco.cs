using System.Text;

namespace GetCEP
{
    /// <summary>
    /// Endereço padronizado, independente do provedor que respondeu.
    /// Propriedades de texto nunca são <c>null</c> (valor ausente = <see cref="string.Empty"/>).
    /// </summary>
    public sealed class Endereco
    {
        /// <summary>CEP somente com dígitos (8 caracteres). Ex.: 01001000</summary>
        public string Cep { get; set; } = string.Empty;

        /// <summary>CEP formatado. Ex.: 01001-000</summary>
        public string CepFormatado => CepUtil.Format(Cep);

        /// <summary>Tipo do logradouro (Rua, Avenida, Praça...), quando identificável.</summary>
        public string TipoLogradouro { get; set; } = string.Empty;

        /// <summary>Logradouro completo, incluindo o tipo. Ex.: Praça da Sé</summary>
        public string Logradouro { get; set; } = string.Empty;

        /// <summary>Complemento informado pelos Correios. Ex.: lado ímpar</summary>
        public string Complemento { get; set; } = string.Empty;

        /// <summary>Bairro.</summary>
        public string Bairro { get; set; } = string.Empty;

        /// <summary>Município (cidade).</summary>
        public string Municipio { get; set; } = string.Empty;

        /// <summary>Sigla da UF. Ex.: SP</summary>
        public string Uf { get; set; } = string.Empty;

        /// <summary>Nome do estado. Ex.: São Paulo</summary>
        public string Estado { get; set; } = string.Empty;

        /// <summary>Região do país. Ex.: Sudeste</summary>
        public string Regiao { get; set; } = string.Empty;

        /// <summary>Código IBGE do município (7 dígitos). Ex.: 3550308</summary>
        public string CodigoIbge { get; set; } = string.Empty;

        /// <summary>Código IBGE da UF (2 dígitos). Ex.: 35</summary>
        public string CodigoIbgeUf { get; set; } = string.Empty;

        /// <summary>DDD da localidade. Ex.: 11</summary>
        public string Ddd { get; set; } = string.Empty;

        /// <summary>Latitude, quando o provedor informa.</summary>
        public double? Latitude { get; set; }

        /// <summary>Longitude, quando o provedor informa.</summary>
        public double? Longitude { get; set; }

        /// <summary>Nome do provedor que retornou os dados.</summary>
        public string Provedor { get; set; } = string.Empty;

        /// <summary>Cria uma cópia rasa do endereço.</summary>
        public Endereco Clone() => (Endereco)MemberwiseClone();

        /// <summary>Endereço em uma linha. Ex.: Praça da Sé, lado ímpar - Sé, São Paulo/SP - CEP 01001-000</summary>
        public override string ToString()
        {
            var sb = new StringBuilder(96);
            sb.Append(Logradouro);
            if (Complemento.Length > 0) sb.Append(", ").Append(Complemento);
            if (Bairro.Length > 0) sb.Append(sb.Length > 0 ? " - " : string.Empty).Append(Bairro);
            if (Municipio.Length > 0) sb.Append(sb.Length > 0 ? ", " : string.Empty).Append(Municipio);
            if (Uf.Length > 0) sb.Append('/').Append(Uf);
            if (Cep.Length > 0) sb.Append(sb.Length > 0 ? " - " : string.Empty).Append("CEP ").Append(CepFormatado);
            return sb.ToString();
        }
    }
}
