using System;
using GetCEP;

namespace GetCEP.Sample
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            var ceps = args.Length > 0 ? args : new[] { "01001-000", "20040-020", "00000000", "123" };

            // 1) Uso mais simples: instância compartilhada com fallback ViaCEP -> BrasilAPI -> AwesomeAPI -> OpenCEP.
            foreach (var cep in ceps)
            {
                var result = CepClient.Default.Get(cep);
                Console.WriteLine($"[{cep}] {result.Status} em {result.Elapsed.TotalMilliseconds:0} ms");
                if (result.Success) Console.WriteLine("    " + result.Data);
                foreach (var attempt in result.Attempts) Console.WriteLine("    - " + attempt);
            }

            // 2) Cada provedor individualmente (verifica transporte e parsers reais).
            var failures = 0;
            using (var client = new CepClient(new CepClientOptions { Cache = null }))
            {
                foreach (var name in client.ProviderNames)
                {
                    var r = client.GetFromProvider("01001000", name);
                    Console.WriteLine($"{name,-12} {r.Status,-9} {r.Elapsed.TotalMilliseconds,6:0} ms  {(r.Success ? r.Data!.ToString() : r.ErrorMessage)}");
                    if (!r.Success) failures++;
                }
            }

            return failures;
        }
    }
}
