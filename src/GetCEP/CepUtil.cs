using System;

namespace GetCEP
{
    /// <summary>Utilitários de validação e formatação de CEP (sem Regex e sem alocações desnecessárias).</summary>
    public static class CepUtil
    {
        /// <summary>
        /// Normaliza o CEP para 8 dígitos. Aceita separadores comuns ("01001-000", "01.001-000", " 01001000 ").
        /// </summary>
        /// <returns><c>true</c> se o CEP tiver exatamente 8 dígitos.</returns>
        public static bool TryNormalize(string? cep, out string normalized)
        {
            normalized = string.Empty;
            if (cep == null) return false;

            if (cep.Length == 8 && IsAllDigits(cep))
            {
                normalized = cep;
                return true;
            }

            var buffer = new char[8];
            var count = 0;
            foreach (var c in cep)
            {
                if (c >= '0' && c <= '9')
                {
                    if (count == 8) return false;
                    buffer[count++] = c;
                }
                else if (c != '-' && c != '.' && c != ' ' && c != '\t')
                {
                    return false;
                }
            }

            if (count != 8) return false;
            normalized = new string(buffer);
            return true;
        }

        /// <summary>Normaliza o CEP para 8 dígitos ou lança <see cref="ArgumentException"/>.</summary>
        public static string Normalize(string cep)
        {
            if (!TryNormalize(cep, out var normalized))
                throw new ArgumentException("CEP inválido. Informe 8 dígitos (ex.: 01001-000 ou 01001000).", nameof(cep));
            return normalized;
        }

        /// <summary>Indica se o CEP tem formato válido.</summary>
        public static bool IsValid(string? cep) => TryNormalize(cep, out _);

        /// <summary>Formata o CEP como 00000-000. Retorna o valor original se não for válido.</summary>
        public static string Format(string? cep)
        {
            if (!TryNormalize(cep, out var n)) return cep ?? string.Empty;
            return string.Concat(n.Substring(0, 5), "-", n.Substring(5, 3));
        }

        private static bool IsAllDigits(string s)
        {
            foreach (var c in s)
            {
                if (c < '0' || c > '9') return false;
            }
            return true;
        }
    }
}
