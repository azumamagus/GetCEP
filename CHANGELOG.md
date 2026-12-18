# Changelog

Todas as mudanças relevantes deste projeto são documentadas aqui.
O formato segue [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o projeto usa [Versionamento Semântico](https://semver.org/lang/pt-BR/).

## [1.0.1] - 2026-12-18

### Corrigido
- README do pacote: removido HTML do título, que o nuget.org não renderiza.

### Interno
- CI e release agora compilam, testam (.NET 8) e empacotam em Linux; os testes em .NET Framework 4.8 rodam em um job Windows paralelo.

## [1.0.0] - 2026-12-18

### Adicionado
- Consulta de CEP com fallback automático entre ViaCEP, BrasilAPI, AwesomeAPI e OpenCEP (padrão), além de República Virtual e CEP Aberto (opcionais).
- Modelo `Endereco` padronizado, com estado, região e código IBGE da UF completados pela biblioteca.
- Estratégias `Sequential`, `Hedged` (padrão) e `Parallel`, com cancelamento das requisições perdedoras.
- Roteamento adaptativo: hedge pela latência medida de cada provedor e rebaixamento de provedores lentos.
- Deduplicação de consultas simultâneas ao mesmo CEP (single-flight).
- Cache LRU em memória (`MemoryCepCache`), cache de "não encontrado" e interface assíncrona `ICepCache` para caches externos (Redis, SQLite etc.), com `CacheTimeout` e base `SyncCepCache` para caches síncronos.
- Circuit breaker por provedor, com suporte a HTTP 429 e `Retry-After`.
- Preset `CepClientOptions.ForMobile()` e pilha HTTP nativa no Android/iOS/Mac Catalyst/tvOS e no navegador.
- Suporte a .NET Framework 4.0 a 4.8.1, .NET Standard 2.0 e .NET 8+ (trimming/AOT), sem dependências.

[1.0.1]: https://github.com/azumamagus/GetCEP/releases/tag/v1.0.1
[1.0.0]: https://github.com/azumamagus/GetCEP/releases/tag/v1.0.0
