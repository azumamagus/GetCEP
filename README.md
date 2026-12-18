# <img src="https://raw.githubusercontent.com/azumamagus/GetCEP/main/assets/icon.png" width="40" align="top" alt=""> GetCEP

[![NuGet](https://img.shields.io/nuget/v/GetCEP.svg?logo=nuget)](https://www.nuget.org/packages/GetCEP/)
[![Downloads](https://img.shields.io/nuget/dt/GetCEP.svg)](https://www.nuget.org/packages/GetCEP/)
[![CI](https://github.com/azumamagus/GetCEP/actions/workflows/ci.yml/badge.svg)](https://github.com/azumamagus/GetCEP/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-4.0%20%7C%20Standard%202.0%20%7C%208%2B-512BD4)](#-plataformas-suportadas)

Biblioteca .NET para consulta de CEP em APIs públicas brasileiras, com **fallback automático** entre provedores, **retorno padronizado**, cache e circuit breaker. **Sem nenhuma dependência.**

## 📋 Características

- ✅ **Multi-Target real**: .NET Framework **4.0 a 4.8.1**, **.NET Standard 2.0** e **.NET 8+** (9, 10...)
- 🔄 **Fallback automático**: se um provedor falhar, o próximo é consultado
- ⚡ **Requisições "hedged" adaptativas**: se o provedor principal demorar mais que o normal *para a rede atual*, um segundo é disparado em paralelo e vence quem responder primeiro
- 📈 **Roteamento adaptativo**: mede a latência de cada provedor e rebaixa os que estão claramente lentos
- 🔗 **Deduplicação de consultas (single-flight)**: várias chamadas simultâneas ao mesmo CEP geram **uma** requisição
- 🎯 **Retorno padronizado**: mesmo modelo `Endereco` para qualquer provedor (UF, estado, região, IBGE, DDD, coordenadas...)
- 🧠 **Cache LRU em memória** (configurável ou substituível por Redis/SQLite etc.) e **cache de "não encontrado"**
- 🛡️ **Circuit breaker**: provedores fora do ar ou com HTTP 429 vão para o fim da fila automaticamente
- 📱 **Pronta para mobile/3G**: preset `CepClientOptions.ForMobile()` e pilha HTTP nativa no Android/iOS (MAUI)
- 📦 **Zero dependências**: nada de `System.Net.Http`, `Newtonsoft` ou `System.Text.Json` para conflitar com seu projeto
- 🧵 **Sem deadlock**: os métodos síncronos (`Get`) podem ser usados com segurança em WinForms/WPF/ASP.NET clássico
- 🔌 **Extensível**: crie seu próprio provedor em poucas linhas

### Provedores

| Provedor | Padrão | Chave | Observações |
|---|:---:|:---:|---|
| [ViaCEP](https://viacep.com.br) | ✅ 1º | Não | Retorna complemento, IBGE, DDD, GIA/SIAFI |
| [BrasilAPI](https://brasilapi.com.br) (v2) | ✅ 2º | Não | Retorna coordenadas e IBGE |
| [AwesomeAPI](https://cep.awesomeapi.com.br) | ✅ 3º | Não | Retorna tipo de logradouro, coordenadas, IBGE e DDD |
| [OpenCEP](https://opencep.com) | ✅ 4º | Não | Mesmo formato do ViaCEP |
| [República Virtual](http://cep.republicavirtual.com.br) | — | Não | Apenas HTTP (sem TLS) e instável |
| [CEP Aberto](https://www.cepaberto.com) | — | **Sim** (gratuita) | Limite de 1 req/s |

## 📦 Instalação

```bash
dotnet add package GetCEP
```

Ou via NuGet Package Manager:

```
Install-Package GetCEP
```

## 🚀 Uso Básico

```csharp
using GetCEP;

// Instância compartilhada, pronta para uso (thread-safe)
var result = await CepClient.Default.GetAsync("01001-000");

if (result.Success)
{
    var e = result.Data;
    Console.WriteLine($"{e.Logradouro}, {e.Bairro} - {e.Municipio}/{e.Uf}");
    Console.WriteLine($"IBGE: {e.CodigoIbge} | DDD: {e.Ddd} | Região: {e.Regiao}");
    Console.WriteLine($"Fonte: {result.Provider} em {result.Elapsed.TotalMilliseconds} ms");
}
else
{
    // CepStatus.NotFound, CepStatus.InvalidCep ou CepStatus.Failed
    Console.WriteLine($"{result.Status}: {result.ErrorMessage}");
}
```

### Síncrono (.NET Framework, WinForms, código legado)

```csharp
var result = CepClient.Default.Get("01001000");
```

### Preferindo exceções

```csharp
Endereco endereco = (await CepClient.Default.GetAsync("01001000")).EnsureSuccess(); // lança CepException
```

### Diagnóstico: o que aconteceu em cada provedor

```csharp
foreach (var attempt in result.Attempts)
    Console.WriteLine(attempt); // "BrasilAPI: Timeout (5003 ms) - Tempo limite de 5000 ms excedido."
```

### Validação e formatação

```csharp
CepUtil.IsValid("01001-000");   // true
CepUtil.Normalize("01.001-000"); // "01001000"
CepUtil.Format("01001000");      // "01001-000"
```

Um CEP inválido **não gera nenhuma requisição** (retorna `CepStatus.InvalidCep` imediatamente).

### Tratando o resultado

A consulta **não lança exceção** em situações esperadas; verifique `result.Status`:

| `Status` | Significado | O que fazer |
|---|---|---|
| `Success` | Endereço em `result.Data` | — |
| `NotFound` | Os provedores responderam que o CEP não existe | Peça para o usuário conferir o CEP |
| `InvalidCep` | Formato inválido (não são 8 dígitos); nenhuma requisição feita | Validar a entrada |
| `Failed` | Nenhum provedor respondeu (sem rede, timeouts, todos fora do ar) | Tentar novamente mais tarde / modo offline |

Outras propriedades úteis: `Provider` (quem respondeu), `Elapsed`, `FromCache`, `ErrorMessage` e `Attempts` (diagnóstico por provedor).
Cancelamento via `CancellationToken` resulta em `OperationCanceledException` (task cancelada), como em qualquer API .NET.

## 📄 Modelo `Endereco`

| Propriedade | Exemplo | Observação |
|---|---|---|
| `Cep` / `CepFormatado` | `01001000` / `01001-000` | |
| `TipoLogradouro` | `Praça` | Fornecido pelo provedor ou detectado pelo logradouro |
| `Logradouro` | `Praça da Sé` | |
| `Complemento` | `lado ímpar` | |
| `Bairro` | `Sé` | |
| `Municipio` | `São Paulo` | |
| `Uf` / `Estado` / `Regiao` | `SP` / `São Paulo` / `Sudeste` | Estado e região são completados pela biblioteca |
| `CodigoIbge` / `CodigoIbgeUf` | `3550308` / `35` | |
| `Ddd` | `11` | Quando o provedor informa |
| `Latitude` / `Longitude` | `-23.5475` | `null` quando indisponível |
| `Provedor` | `ViaCEP` | Quem respondeu |

Nenhuma propriedade texto é `null`: campos não informados vêm como `""`.

## ⚙️ Configuração

```csharp
var client = new CepClient(new CepClientOptions
{
    Strategy = CepLookupStrategy.Hedged,        // Sequential | Hedged (padrão) | Parallel
    HedgeDelay = TimeSpan.FromMilliseconds(1500), // usado enquanto o provedor ainda não tem latência medida
    AdaptiveRouting = true,                     // hedge pela latência medida + rebaixa provedores lentos
    ProviderTimeout = TimeSpan.FromSeconds(5),  // por provedor
    TotalTimeout = TimeSpan.FromSeconds(15),    // da consulta inteira
    ContinueOnNotFound = true,                  // confirma "não encontrado" em outro provedor
    Cache = new MemoryCepCache(capacity: 5000, timeToLive: TimeSpan.FromDays(7)),
    CacheTimeout = TimeSpan.FromSeconds(1),     // só para ICepCache assíncrono (Redis etc.)
    NotFoundCacheDuration = TimeSpan.FromMinutes(10), // TimeSpan.Zero desativa
    CircuitBreakerThreshold = 3,                // falhas seguidas para "abrir" um provedor
    CircuitBreakerDuration = TimeSpan.FromSeconds(30),
});
```

> Crie o `CepClient` **uma vez** e reutilize (ou use `CepClient.Default`). Ele é thread-safe: todas as operações podem ser chamadas de várias threads ao mesmo tempo, e cada chamador recebe sua própria cópia do `Endereco`.

### Estratégias

| Estratégia | Comportamento | Quando usar |
|---|---|---|
| `Sequential` | Um provedor por vez; próximo só após falha | Economizar requisições ao máximo |
| `Hedged` *(padrão)* | Próximo provedor é disparado em caso de falha **ou** se o atual passar de `HedgeDelay` | Melhor equilíbrio entre latência e carga |
| `Parallel` | Todos ao mesmo tempo, vence o primeiro sucesso | Menor latência possível |

Quando um provedor vence, as requisições restantes são **canceladas**.

### Roteamento adaptativo

Com `AdaptiveRouting = true` (padrão), o cliente mantém uma média móvel (EWMA) da latência de cada provedor:

- **Hedge pela rede real**: o backup é disparado após ~3× a latência típica do provedor (entre 400 ms e `ProviderTimeout`), em vez de um valor fixo. Em fibra o backup sai cedo quando algo trava; em 3G ele não é disparado à toa (evita dobrar o tráfego).
- **Rebaixamento de lentos**: um provedor claramente mais lento que o melhor (3× e +300 ms) vai para o fim da fila. A ordem configurada é preservada no resto, para que os dados mais completos (ex.: complemento e DDD do ViaCEP) continuem tendo preferência.
- Medições expiram após 10 minutos sem uso, então uma troca de Wi-Fi para 4G/3G não "envenena" o roteamento.

### Deduplicação e cache de "não encontrado"

- **Single-flight**: se uma tela dispara a mesma consulta várias vezes (digitação, re-render, duplo clique), chamadas simultâneas ao mesmo CEP compartilham **uma** requisição. Se um chamador cancelar, os demais continuam; a requisição só é abortada quando todos cancelarem.
- **Cache negativo**: um CEP que *todos* os provedores consultados disseram não existir fica em cache por `NotFoundCacheDuration` (padrão 10 min). Se algum provedor falhou, o resultado não é cacheado.

## 📱 Apps móveis (MAUI/Xamarin) e redes 3G

```csharp
// Crie uma vez (ex.: singleton no MauiProgram) e reutilize
builder.Services.AddSingleton<ICepClient>(_ => new CepClient(CepClientOptions.ForMobile()));
```

`ForMobile()` ajusta os padrões para redes de alta latência e perda de pacotes:

| Opção | Padrão | `ForMobile()` | Por quê |
|---|---|---|---|
| `HedgeDelay` (sem medição) | 1,5 s | 2,5 s | Conexão fria em 3G (DNS + TCP + TLS) leva 1–2,5 s |
| `ProviderTimeout` | 5 s | 10 s | Evita abandonar uma resposta que já estava chegando |
| `TotalTimeout` | 15 s | 30 s | |
| `Cache` | 1.024 itens / 24 h | 512 itens / 7 dias | Menos memória; endereço de CEP quase nunca muda |
| `NotFoundCacheDuration` | 10 min | 1 h | Evita repetir consultas inúteis |
| `CircuitBreakerDuration` | 30 s | 60 s | |

O que a biblioteca já faz por você no celular:

- **Pilha HTTP nativa** no Android, iOS, Mac Catalyst e tvOS (`AndroidMessageHandler`/`NSUrlSessionHandler`), que respeita proxy/VPN do aparelho e a troca Wi-Fi ↔ dados móveis.
- **Respostas compactadas** (gzip/deflate) e conexões reaproveitadas; o corpo de uma resposta típica tem menos de 0,5 KB.
- **DLL pequena e sem dependências**, compatível com trimming/AOT.

Recomendações:

- Use **sempre `GetAsync`** na interface. O `Get` síncrono bloqueia a thread que chamou: na UI isso trava a tela (e pode gerar ANR no Android).
- Passe um `CancellationToken` quando o usuário sair da tela ou continuar digitando.
- Para funcionar **offline**, implemente `ICepCache` (ou `SyncCepCache`) com armazenamento persistente (SQLite, `Preferences`) e atribua em `Cache`.
- **Blazor WebAssembly**: use apenas `GetAsync`. O navegador não permite bloquear a thread (`Get` lança `PlatformNotSupportedException`) e os provedores precisam aceitar CORS (os quatro provedores padrão aceitam).

### Escolhendo/ordenando provedores

```csharp
var options = new CepClientOptions();
options.Providers.Clear();
options.Providers.Add(CepProviders.BrasilApi);
options.Providers.Add(CepProviders.ViaCep);
options.Providers.Add(CepProviders.CepAberto("SEU_TOKEN")); // https://www.cepaberto.com/api_key

var client = new CepClient(options);

// Consultar um provedor específico (ignora a leitura do cache)
var r = await client.GetFromProviderAsync("01001000", "BrasilAPI");
```

### Criando um provedor

Provedores apenas **descrevem a requisição** e **interpretam a resposta**; HTTP, timeout, fallback, cache e normalização ficam por conta da biblioteca. Por isso são fáceis de testar sem rede.

```csharp
using GetCEP;
using GetCEP.Providers;

public sealed class MeuProvider : CepProvider
{
    public override string Name => "MeuProvider";

    public override CepProviderRequest CreateRequest(string cep)
    {
        var request = new CepProviderRequest("https://api.exemplo.com/cep/" + cep);
        request.Headers["X-Api-Key"] = "...";
        return request;
    }

    public override CepProviderResult Parse(string cep, CepHttpResponse response)
    {
        if (response.StatusCode == 404) return CepProviderResult.NotFound();
        if (!response.IsSuccessStatusCode) return CepProviderResult.Error($"HTTP {response.StatusCode}");

        var json = response.Json; // parser JSON embutido: chaves aninhadas com ponto ("cidade.nome")
        return CepProviderResult.Found(new Endereco
        {
            Logradouro = json.Get("rua"),
            Bairro = json.Get("bairro"),
            Municipio = json.Get("cidade.nome"),
            Uf = json.Get("uf"),
            Latitude = json.GetDouble("lat")
        });
    }
}
```

HTTP 429 e 5xx são tratados pela biblioteca antes de `Parse`.

### Cache

Por padrão cada `CepClient` usa um `MemoryCepCache` (LRU, **1.024 CEPs**, validade de **24 h**, thread-safe). Em consultas repetidas não há rede nenhuma e o resultado vem com `FromCache = true`.

```csharp
new CepClientOptions { Cache = new MemoryCepCache(capacity: 10_000, timeToLive: TimeSpan.FromDays(30)) };
new CepClientOptions { Cache = null }; // desativa
```

- O cliente guarda e devolve **cópias** do `Endereco`: alterar o objeto retornado não afeta o cache.
- Somente sucessos vão para `Cache`. CEPs inexistentes vão para um cache separado, controlado por `NotFoundCacheDuration`.
- `GetFromProviderAsync` não lê do cache (serve para diagnóstico), mas grava os sucessos nele.

Para Redis, `IDistributedCache`, SQLite etc., implemente `ICepCache`, que é **assíncrona**:

```csharp
public sealed class RedisCepCache : ICepCache
{
    private readonly IDatabase _redis;
    public RedisCepCache(IDatabase redis) => _redis = redis;

    public async Task<Endereco?> GetAsync(string cep, CancellationToken ct)
    {
        var json = await _redis.StringGetAsync("cep:" + cep);
        return json.HasValue ? JsonSerializer.Deserialize<Endereco>(json!) : null;
    }

    public Task SetAsync(string cep, Endereco endereco, CancellationToken ct) =>
        _redis.StringSetAsync("cep:" + cep, JsonSerializer.Serialize(endereco), TimeSpan.FromDays(30));
}
```

- Se a leitura falhar ou passar de `CacheTimeout` (padrão **1 s**), ela é cancelada e a consulta segue pela rede.
- A gravação é disparada **sem aguardar** (não atrasa a resposta) e suas falhas são ignoradas.

Para caches **síncronos** (memória, arquivo local), herde de `SyncCepCache` e implemente só `TryGet`/`Set`. O cliente chama esses métodos direto, sem alocar `Task`. É assim que o `MemoryCepCache` funciona.

```csharp
public sealed class MeuCache : SyncCepCache
{
    public override bool TryGet(string cep, out Endereco? endereco) { /* ... */ }
    public override void Set(string cep, Endereco endereco) { /* ... */ }
}
```

### Injeção de dependência / HttpClient próprio (.NET Standard 2.0 e .NET 8+)

```csharp
services.AddSingleton<ICepClient>(sp => new CepClient(new CepClientOptions
{
    HttpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("cep")
}));
```

Sem `HttpClient` informado, a biblioteca usa uma instância compartilhada por processo (com `SocketsHttpHandler` e reciclagem de conexões no .NET 8+), evitando *socket exhaustion*.

### Proxy

```csharp
var client = new CepClient(new CepClientOptions { Proxy = new WebProxy("http://proxy:8080") });
```

## 🎯 Plataformas suportadas

| Seu projeto | Assembly usado | Transporte HTTP |
|---|---|---|
| .NET Framework 4.0 | `net40` | `HttpWebRequest` |
| .NET Framework 4.5 – 4.8.1 | `net45` | `HttpWebRequest` |
| .NET Core 2.x/3.x, .NET 5–7, Mono, Xamarin, Unity | `netstandard2.0` | `HttpClient` |
| .NET 8, 9, 10+ (Windows/Linux/macOS) | `net8.0` | `HttpClient` + `SocketsHttpHandler` (trimming/AOT) |
| .NET MAUI (Android/iOS/Mac Catalyst) | `net8.0` | `HttpClient` + handler nativo da plataforma |
| Blazor WebAssembly | `net8.0` | `HttpClient` + Fetch API do navegador |

No .NET Framework, o TLS 1.2 é habilitado automaticamente (necessário para as APIs atuais). Desative com `EnableTls12 = false` se a sua aplicação já gerencia `ServicePointManager.SecurityProtocol`.

> **.NET 4.0**: requer Windows com suporte a TLS 1.2 (Windows 7 SP1+/Server 2008 R2+) e o .NET 4.5+ instalado na máquina, que é o que efetivamente provê o TLS 1.2.

## 🏗️ Arquitetura

```
CepClient (fachada, thread-safe)
 ├─ CepUtil           → valida/normaliza sem Regex
 ├─ ICepCache         → assíncrono (Redis/SQLite, com timeout) | SyncCepCache → MemoryCepCache (LRU + TTL)
 ├─ CacheRead         → leitura de cache assíncrono com timeout e cancelamento
 ├─ SharedLookup      → single-flight: uma requisição por CEP em andamento
 ├─ LookupOperation   → motor único: Sequential / Hedged / Parallel + timeouts + cancelamento
 ├─ ProviderSlot      → circuit breaker lock-free + latência (EWMA) por provedor
 ├─ IHttpTransport    → HttpWebRequest (.NET Framework) | HttpClient (demais)
 ├─ CepProvider       → ViaCEP, BrasilAPI, AwesomeAPI, OpenCEP, ... (puros, sem I/O)
 └─ EnderecoNormalizer→ completa UF/estado/região/IBGE, trim, tipo de logradouro
```

### Desempenho

Medições reais (conexão residencial em São Paulo, conexão já aquecida):

| Provedor | Latência típica | Observação |
|---|---|---|
| BrasilAPI / AwesomeAPI / OpenCEP | 15–60 ms | Servidos pela borda da Cloudflare no Brasil |
| ViaCEP | ~120 ms | Servidor nos EUA; primeira conexão ~500 ms |
| Cache em memória | < 1 µs | Sem acesso à rede |

A primeira consulta paga o custo de DNS + TLS; as seguintes reutilizam a conexão.

## 🧪 Testes

```bash
dotnet test
```

Os testes não dependem de rede (transporte simulado). Para testar contra as APIs reais:

```bash
dotnet run --project samples/GetCEP.Sample -f net8.0
```

## 🤝 Contribuindo

Issues e pull requests são bem-vindos. Para adicionar um provedor, implemente `CepProvider`, inclua testes de parsing com respostas reais em `tests/GetCEP.Tests` e rode `dotnet test`.

## 📝 Licença

Este projeto está licenciado sob a licença MIT - veja o arquivo [LICENSE](LICENSE) para detalhes.

## 🙏 Agradecimentos

Aos mantenedores do ViaCEP, BrasilAPI, AwesomeAPI, OpenCEP, República Virtual e CEP Aberto por disponibilizarem seus serviços gratuitamente, e ao projeto [ACBr](https://projetoacbr.com.br) pela referência de provedores.
