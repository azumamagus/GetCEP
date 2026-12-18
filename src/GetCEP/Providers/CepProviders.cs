using System.Collections.Generic;

namespace GetCEP.Providers
{
    /// <summary>Instâncias prontas (singletons) dos provedores embutidos.</summary>
    public static class CepProviders
    {
        /// <summary>ViaCEP.</summary>
        public static readonly CepProvider ViaCep = new ViaCepProvider();

        /// <summary>BrasilAPI v2.</summary>
        public static readonly CepProvider BrasilApi = new BrasilApiProvider();

        /// <summary>AwesomeAPI.</summary>
        public static readonly CepProvider AwesomeApi = new AwesomeApiProvider();

        /// <summary>OpenCEP.</summary>
        public static readonly CepProvider OpenCep = new OpenCepProvider();

        /// <summary>República Virtual (somente HTTP, instável).</summary>
        public static readonly CepProvider RepublicaVirtual = new RepublicaVirtualProvider();

        /// <summary>CEP Aberto (exige token).</summary>
        public static CepProvider CepAberto(string token) => new CepAbertoProvider(token);

        /// <summary>Lista padrão, na ordem de prioridade: ViaCEP, BrasilAPI, AwesomeAPI, OpenCEP.</summary>
        public static List<CepProvider> CreateDefaultList() => new List<CepProvider> { ViaCep, BrasilApi, AwesomeApi, OpenCep };
    }
}
