using System;
using System.Collections.Generic;
using System.Net;
using GetCEP.Providers;
#if !NETFRAMEWORK
using System.Net.Http;
#endif

namespace GetCEP
{
    /// <summary>Estratégia de fallback entre provedores.</summary>
    public enum CepLookupStrategy
    {
        /// <summary>
        /// Um provedor por vez; o próximo só é chamado quando o anterior falha.
        /// Menor uso de rede; latência maior quando um provedor está lento.
        /// </summary>
        Sequential,

        /// <summary>
        /// (Padrão) Começa pelo primeiro provedor; se ele não responder em <see cref="CepClientOptions.HedgeDelay"/>,
        /// dispara o próximo em paralelo e usa a primeira resposta válida. Falhas disparam o próximo imediatamente.
        /// Equilíbrio entre latência e carga.
        /// </summary>
        Hedged,

        /// <summary>Dispara todos os provedores ao mesmo tempo e usa a primeira resposta válida. Menor latência, maior carga.</summary>
        Parallel
    }

    /// <summary>Configuração do <see cref="CepClient"/>. Os valores são copiados na criação do cliente.</summary>
    public sealed class CepClientOptions
    {
        /// <summary>
        /// Provedores, em ordem de prioridade. Padrão: ViaCEP, BrasilAPI, AwesomeAPI, OpenCEP.
        /// Use <c>Providers.Clear()</c> e <c>Providers.Add(...)</c> para personalizar.
        /// </summary>
        public IList<CepProvider> Providers { get; } = CepProviders.CreateDefaultList();

        /// <summary>Estratégia de fallback. Padrão: <see cref="CepLookupStrategy.Hedged"/>.</summary>
        public CepLookupStrategy Strategy { get; set; } = CepLookupStrategy.Hedged;

        /// <summary>
        /// Tempo de espera antes de acionar o próximo provedor na estratégia Hedged. Padrão: 1,5 s.
        /// Com <see cref="AdaptiveRouting"/> ligado, este valor só é usado enquanto não há latência medida para o provedor.
        /// </summary>
        public TimeSpan HedgeDelay { get; set; } = TimeSpan.FromMilliseconds(1500);

        /// <summary>
        /// Roteamento adaptativo. Padrão: <c>true</c>.
        /// <list type="bullet">
        /// <item>A ordem de <see cref="Providers"/> é mantida (ela define a riqueza dos dados), mas provedores claramente lentos
        /// na rede do usuário (3x mais lentos que o melhor e +300 ms) descem na fila. Medições expiram após 10 min.</item>
        /// <item>O atraso do hedge passa a ser ~3x a latência do provedor (mín. 400 ms, máx. <see cref="ProviderTimeout"/>),
        /// evitando requisições duplicadas em redes lentas (3G) e respondendo mais rápido em redes boas.</item>
        /// </list>
        /// Use <c>false</c> para respeitar sempre a ordem de <see cref="Providers"/> e o <see cref="HedgeDelay"/> fixo.
        /// </summary>
        public bool AdaptiveRouting { get; set; } = true;

        /// <summary>Timeout de cada requisição a um provedor. Padrão: 5 s.</summary>
        public TimeSpan ProviderTimeout { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>Tempo máximo da consulta completa (todas as tentativas). Padrão: 15 s.</summary>
        public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// Quando um provedor diz que o CEP não existe, consulta os demais (as bases diferem entre si).
        /// Padrão: <c>true</c>. Use <c>false</c> para reduzir requisições com CEPs inexistentes.
        /// </summary>
        public bool ContinueOnNotFound { get; set; } = true;

        /// <summary>Cache de endereços encontrados. Padrão: memória, 1024 CEPs, 24 h. Use <c>null</c> para desativar.</summary>
        public ICepCache? Cache { get; set; } = new MemoryCepCache();

        /// <summary>
        /// Tempo máximo de espera pela leitura de um cache assíncrono (<see cref="ICepCache.GetAsync"/>). Se passar disso,
        /// a leitura é cancelada e a consulta segue pela rede. Não se aplica a <see cref="SyncCepCache"/>. Padrão: 1 s.
        /// </summary>
        public TimeSpan CacheTimeout { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>
        /// Por quanto tempo lembrar que um CEP não existe (todos os provedores consultados responderam "não encontrado"),
        /// evitando novas idas à rede quando o usuário repete o mesmo CEP. Padrão: 10 min. Use <see cref="TimeSpan.Zero"/> para desativar.
        /// </summary>
        public TimeSpan NotFoundCacheDuration { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>Falhas consecutivas para "abrir o circuito" de um provedor (ele passa para o fim da fila). Padrão: 3.</summary>
        public int CircuitBreakerThreshold { get; set; } = 3;

        /// <summary>Tempo que um provedor fica no fim da fila após abrir o circuito. Padrão: 30 s.</summary>
        public TimeSpan CircuitBreakerDuration { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>User-Agent enviado nas requisições.</summary>
        public string UserAgent { get; set; } = "GetCEP/1.0 (+https://github.com/azumamagus/GetCEP)";

        /// <summary>Proxy HTTP opcional.</summary>
        public IWebProxy? Proxy { get; set; }

#if NETFRAMEWORK
        /// <summary>
        /// Habilita TLS 1.2 em <see cref="ServicePointManager.SecurityProtocol"/> (adiciona, nunca remove protocolos).
        /// Necessário para apps que miram .NET Framework 4.0-4.6. Padrão: <c>true</c>.
        /// </summary>
        public bool EnableTls12 { get; set; } = true;
#else
        /// <summary>
        /// <see cref="System.Net.Http.HttpClient"/> próprio (ex.: vindo de IHttpClientFactory). Não é descartado pelo cliente.
        /// Quando <c>null</c>, usa um HttpClient compartilhado pelo processo, com pool de conexões.
        /// </summary>
        public HttpClient? HttpClient { get; set; }
#endif

        /// <summary>
        /// Configuração recomendada para apps móveis e redes instáveis (3G/4G fraco):
        /// timeouts maiores, hedge inicial mais conservador e caches mais longos.
        /// </summary>
        public static CepClientOptions ForMobile() => new CepClientOptions
        {
            Strategy = CepLookupStrategy.Hedged,
            AdaptiveRouting = true,
            HedgeDelay = TimeSpan.FromMilliseconds(2500),
            ProviderTimeout = TimeSpan.FromSeconds(10),
            TotalTimeout = TimeSpan.FromSeconds(30),
            Cache = new MemoryCepCache(capacity: 512, timeToLive: TimeSpan.FromDays(7)),
            NotFoundCacheDuration = TimeSpan.FromHours(1),
            CircuitBreakerDuration = TimeSpan.FromSeconds(60)
        };
    }
}
