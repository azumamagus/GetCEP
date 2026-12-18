using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Providers;
using Xunit;

namespace GetCEP.Tests
{
    public class CepClientEngineTests
    {
        private static CepClient Create(FakeTransport transport, Action<CepClientOptions>? configure = null)
        {
            var options = new CepClientOptions { Cache = null, Strategy = CepLookupStrategy.Sequential };
            configure?.Invoke(options);
            return new CepClient(options, transport);
        }

        [Fact]
        public async Task InvalidCep_DoesNotCallAnyProvider()
        {
            var transport = new FakeTransport();
            var result = await Create(transport).GetAsync("123");

            Assert.Equal(CepStatus.InvalidCep, result.Status);
            Assert.Empty(transport.Calls);
            Assert.Throws<CepException>(() => result.EnsureSuccess());
        }

        [Fact]
        public async Task Sequential_FallsBackOnFailureAndInvalidResponse()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 503, "down")
                .Respond(Hosts.BrasilApi, 200, "<html>not json</html>")
                .Throw(Hosts.Awesome, new TimeoutException("timeout"))
                .Respond(Hosts.OpenCep, 200, Bodies.OpenCepSe);

            var result = await Create(transport).GetAsync("01001-000");

            Assert.True(result.Success);
            Assert.Equal("OpenCEP", result.Provider);
            Assert.Equal("Sudeste", result.Data!.Regiao);
            Assert.Equal(new[] { AttemptStatus.Failed, AttemptStatus.Failed, AttemptStatus.Timeout, AttemptStatus.Success },
                result.Attempts.Select(a => a.Status).ToArray());
        }

        [Fact]
        public async Task AllFail_ReturnsFailedWithAllAttempts()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 500, "x")
                .Respond(Hosts.BrasilApi, 500, "x")
                .Respond(Hosts.Awesome, 500, "x")
                .Respond(Hosts.OpenCep, 500, "x");

            var result = await Create(transport).GetAsync("01001000");

            Assert.Equal(CepStatus.Failed, result.Status);
            Assert.Equal(4, result.Attempts.Count);
        }

        [Fact]
        public async Task NotFound_ContinuesByDefault_AndReportsNotFoundWhenNobodyFinds()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepNotFound)
                .Respond(Hosts.BrasilApi, 404, Bodies.BrasilApiNotFound)
                .Respond(Hosts.Awesome, 500, "x")
                .Respond(Hosts.OpenCep, 404, Bodies.OpenCepNotFound);

            var result = await Create(transport).GetAsync("00000000");

            Assert.Equal(CepStatus.NotFound, result.Status);
            Assert.Equal(4, transport.Calls.Count);
        }

        [Fact]
        public async Task NotFound_StopsWhenContinueOnNotFoundIsFalse()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepNotFound);

            var result = await Create(transport, o => o.ContinueOnNotFound = false).GetAsync("00000000");

            Assert.Equal(CepStatus.NotFound, result.Status);
            Assert.Single(transport.Calls);
        }

        [Fact]
        public async Task Hedged_LaunchesBackupAfterDelay_AndCancelsTheLoser()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 5000)
                .Respond(Hosts.BrasilApi, 200, Bodies.BrasilApiSe, delayMs: 50);

            var client = Create(transport, o =>
            {
                o.Strategy = CepLookupStrategy.Hedged;
                o.HedgeDelay = TimeSpan.FromMilliseconds(100);
            });

            var sw = Stopwatch.StartNew();
            var result = await client.GetAsync("01001000");
            sw.Stop();

            Assert.True(result.Success);
            Assert.Equal("BrasilAPI", result.Provider);
            Assert.True(sw.ElapsedMilliseconds < 2000, $"Demorou {sw.ElapsedMilliseconds} ms");
            Assert.Equal(2, transport.Calls.Count);
            await WaitUntil(() => transport.Canceled.Contains(Hosts.ViaCep));
        }

        [Fact]
        public async Task Hedged_FastPrimary_DoesNotCallBackups()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 10);

            var client = Create(transport, o =>
            {
                o.Strategy = CepLookupStrategy.Hedged;
                o.HedgeDelay = TimeSpan.FromMilliseconds(500);
            });

            var result = await client.GetAsync("01001000");
            await Task.Delay(700);

            Assert.True(result.Success);
            Assert.Single(transport.Calls);
        }

        [Fact]
        public async Task SingleFlight_ConcurrentSameCep_HitsNetworkOnce_AndClonesData()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 200);
            var client = Create(transport);

            var results = await Task.WhenAll(client.GetAsync("01001000"), client.GetAsync("01001-000"), client.GetAsync("01001000"));

            Assert.All(results, r => Assert.True(r.Success));
            Assert.Single(transport.Calls);
            Assert.NotSame(results[0].Data, results[1].Data);
            Assert.NotSame(results[1].Data, results[2].Data);

            await client.GetAsync("01001000");
            Assert.Equal(2, transport.Calls.Count); // terminado o voo, uma nova consulta vai à rede
        }

        [Fact]
        public async Task SingleFlight_OneWaiterCancels_OthersStillGetResult()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 300);
            var client = Create(transport);
            using var cts = new CancellationTokenSource();

            var canceled = client.GetAsync("01001000", cts.Token);
            var survivor = client.GetAsync("01001000");
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled);
            var survivorResult = await survivor;

            Assert.True(survivorResult.Success);
            Assert.Single(transport.Calls);
            Assert.Empty(transport.Canceled);
        }

        [Fact]
        public async Task SingleFlight_AllWaitersCancel_AbortsTheRequest()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 5000);
            var client = Create(transport);
            using var cts1 = new CancellationTokenSource();
            using var cts2 = new CancellationTokenSource();

            var a = client.GetAsync("01001000", cts1.Token);
            var b = client.GetAsync("01001000", cts2.Token);
            cts1.Cancel();
            cts2.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
            await WaitUntil(() => transport.Canceled.Contains(Hosts.ViaCep));
        }

        [Fact]
        public async Task NotFound_IsCached_WhenEveryProviderSaysNotFound()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepNotFound)
                .Respond(Hosts.BrasilApi, 404, Bodies.BrasilApiNotFound)
                .Respond(Hosts.Awesome, 404, Bodies.AwesomeNotFound)
                .Respond(Hosts.OpenCep, 404, Bodies.OpenCepNotFound);
            var client = Create(transport);

            var first = await client.GetAsync("00000000");
            var second = await client.GetAsync("00000000");

            Assert.Equal(CepStatus.NotFound, first.Status);
            Assert.False(first.FromCache);
            Assert.Equal(CepStatus.NotFound, second.Status);
            Assert.True(second.FromCache);
            Assert.Equal(4, transport.Calls.Count);
        }

        [Fact]
        public async Task NotFound_IsNotCached_WhenSomeProviderFailed_OrWhenDisabled()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepNotFound)
                .Respond(Hosts.BrasilApi, 500, "x")
                .Respond(Hosts.Awesome, 404, Bodies.AwesomeNotFound)
                .Respond(Hosts.OpenCep, 404, Bodies.OpenCepNotFound);
            var client = Create(transport);
            await client.GetAsync("00000000");
            await client.GetAsync("00000000");
            Assert.Equal(8, transport.Calls.Count);

            var allNotFound = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepNotFound)
                .Respond(Hosts.BrasilApi, 404, Bodies.BrasilApiNotFound)
                .Respond(Hosts.Awesome, 404, Bodies.AwesomeNotFound)
                .Respond(Hosts.OpenCep, 404, Bodies.OpenCepNotFound);
            var disabled = Create(allNotFound, o => o.NotFoundCacheDuration = TimeSpan.Zero);
            await disabled.GetAsync("00000000");
            var again = await disabled.GetAsync("00000000");
            Assert.False(again.FromCache);
            Assert.Equal(8, allNotFound.Calls.Count);
        }

        [Fact]
        public async Task Adaptive_HedgeUsesMeasuredLatency_InsteadOfFixedDelay()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 10);
            var client = Create(transport, o =>
            {
                o.Strategy = CepLookupStrategy.Hedged;
                o.HedgeDelay = TimeSpan.FromSeconds(4);
            });
            Assert.True((await client.GetAsync("01001000")).Success);

            transport.Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 8000)
                .Respond(Hosts.BrasilApi, 200, Bodies.BrasilApiSe, delayMs: 10);

            var sw = Stopwatch.StartNew();
            var result = await client.GetAsync("01002000");
            sw.Stop();

            Assert.Equal("BrasilAPI", result.Provider);
            Assert.True(sw.ElapsedMilliseconds < 2500, $"Demorou {sw.ElapsedMilliseconds} ms");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Adaptive_DemotesClearlySlowProvider_OnlyWhenEnabled(bool adaptive)
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 700)
                .Respond(Hosts.BrasilApi, 200, Bodies.BrasilApiSe, delayMs: 10);
            var client = Create(transport, o => o.AdaptiveRouting = adaptive);

            await client.GetAsync("01001000");                       // mede ViaCEP (~700 ms)
            await client.GetFromProviderAsync("01002000", "BrasilAPI"); // mede BrasilAPI (~10 ms)
            var result = await client.GetAsync("01003000");

            Assert.Equal(adaptive ? "BrasilAPI" : "ViaCEP", result.Provider);
        }

        [Theory]
        [InlineData("sync")]
        [InlineData("async-faulted")]
        [InlineData("async-throws")]
        public async Task BrokenCache_DoesNotBreakLookup(string mode)
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe);
            ICepCache cache = mode == "sync" ? new ThrowingSyncCache() : new FakeAsyncCache { Mode = mode };
            var client = Create(transport, o => o.Cache = cache);

            var result = await client.GetAsync("01001000");

            Assert.True(result.Success);
            Assert.Equal("ViaCEP", result.Provider);
        }

        [Fact]
        public async Task AsyncCache_HitSkipsNetwork_AndMissIsWrittenBack()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe);
            var cache = new FakeAsyncCache { DelayMs = 20 };
            var client = Create(transport, o => o.Cache = cache);

            var miss = await client.GetAsync("01001000");
            Assert.False(miss.FromCache);
            await WaitUntil(() => cache.Store.ContainsKey("01001000"));

            var hit = await client.GetAsync("01001-000");
            Assert.True(hit.FromCache);
            Assert.Equal("Praça da Sé", hit.Data!.Logradouro);
            Assert.NotSame(cache.Store["01001000"], hit.Data);
            Assert.Single(transport.Calls);
        }

        [Fact]
        public void AsyncCache_BlockingRead_StillHonorsTimeout_InSyncGet()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe);
            var cache = new FakeAsyncCache { Mode = "blocking", DelayMs = 5000 };
            var client = Create(transport, o =>
            {
                o.Cache = cache;
                o.CacheTimeout = TimeSpan.FromMilliseconds(100);
            });

            var sw = Stopwatch.StartNew();
            var result = client.Get("01001000");
            sw.Stop();

            Assert.Equal(CepStatus.Success, result.Status);
            Assert.True(sw.ElapsedMilliseconds < 3000, $"Levou {sw.ElapsedMilliseconds} ms.");
        }

        [Fact]
        public async Task AsyncCache_SlowRead_TimesOutAndGoesToNetwork()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe);
            var cache = new FakeAsyncCache { DelayMs = 10000 };
            var client = Create(transport, o =>
            {
                o.Cache = cache;
                o.CacheTimeout = TimeSpan.FromMilliseconds(100);
            });

            var sw = Stopwatch.StartNew();
            var result = await client.GetAsync("01001000");
            sw.Stop();

            Assert.True(result.Success);
            Assert.False(result.FromCache);
            Assert.True(sw.ElapsedMilliseconds < 3000, $"Demorou {sw.ElapsedMilliseconds} ms");
            await WaitUntil(() => cache.ReadsCanceled == 1);
        }

        [Fact]
        public async Task AsyncCache_UserCancelsDuringRead_ProducesCanceledTask()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe);
            var client = Create(transport, o => o.Cache = new FakeAsyncCache { DelayMs = 10000 });

            using (var cts = new CancellationTokenSource(100))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("01001000", cts.Token));

            Assert.Empty(transport.Calls);
        }

        private sealed class ThrowingSyncCache : SyncCepCache
        {
            public override bool TryGet(string cep, out Endereco? endereco) => throw new InvalidOperationException("disco cheio");
            public override void Set(string cep, Endereco endereco) => throw new InvalidOperationException("disco cheio");
        }

        /// <summary>Simula um cache remoto (Redis etc.) com atraso, falhas e respeito ao cancelamento.</summary>
        private sealed class FakeAsyncCache : ICepCache
        {
            private int _readsCanceled;

            public System.Collections.Concurrent.ConcurrentDictionary<string, Endereco> Store { get; } =
                new System.Collections.Concurrent.ConcurrentDictionary<string, Endereco>();

            public int DelayMs { get; set; }
            public string Mode { get; set; } = "ok";
            public int ReadsCanceled => _readsCanceled;

            public Task<Endereco?> GetAsync(string cep, CancellationToken cancellationToken)
            {
                if (Mode == "blocking")
                {
                    Thread.Sleep(DelayMs); // cache mal implementado: bloqueia antes de devolver a Task
                    return Task.FromResult<Endereco?>(null);
                }
                return GetCoreAsync(cep, cancellationToken);
            }

            private async Task<Endereco?> GetCoreAsync(string cep, CancellationToken cancellationToken)
            {
                if (Mode == "async-throws") throw new InvalidOperationException("redis down");
                await Task.Yield();
                if (Mode == "async-faulted") throw new InvalidOperationException("redis down");
                try
                {
                    if (DelayMs > 0) await Task.Delay(DelayMs, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Increment(ref _readsCanceled);
                    throw;
                }
                return Store.TryGetValue(cep, out var e) ? e : null;
            }

            public async Task SetAsync(string cep, Endereco endereco, CancellationToken cancellationToken)
            {
                if (Mode != "ok") throw new InvalidOperationException("redis down");
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
                Store[cep] = endereco;
            }
        }

        [Fact]
        public async Task Parallel_CallsAllAndFirstSuccessWins()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 3000)
                .Respond(Hosts.BrasilApi, 500, "x", delayMs: 10)
                .Respond(Hosts.Awesome, 200, Bodies.AwesomeSe, delayMs: 100)
                .Respond(Hosts.OpenCep, 200, Bodies.OpenCepSe, delayMs: 3000);

            var result = await Create(transport, o => o.Strategy = CepLookupStrategy.Parallel).GetAsync("01001000");

            Assert.True(result.Success);
            Assert.Equal("AwesomeAPI", result.Provider);
            Assert.Equal(4, transport.Calls.Count);
        }

        [Fact]
        public async Task RateLimited_OpensCircuit_AndProviderMovesToTheEnd()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 429, "", retryAfter: TimeSpan.FromMinutes(1))
                .Respond(Hosts.BrasilApi, 200, Bodies.BrasilApiSe);

            var client = Create(transport);

            var first = await client.GetAsync("01001000");
            Assert.Equal(AttemptStatus.RateLimited, first.Attempts[0].Status);
            Assert.Equal("BrasilAPI", first.Provider);

            while (transport.Calls.TryDequeue(out _)) { }
            var second = await client.GetAsync("01001000");

            Assert.Equal("BrasilAPI", second.Provider);
            Assert.Equal(new[] { Hosts.BrasilApi }, transport.Calls.ToArray());
        }

        [Fact]
        public async Task ProviderTimeout_IsPassedToTransport_AndTotalTimeoutEndsLookup()
        {
            var transport = new FakeTransport()
                .Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 10000);

            var client = Create(transport, o =>
            {
                o.Providers.Clear();
                o.Providers.Add(CepProviders.ViaCep);
                o.TotalTimeout = TimeSpan.FromMilliseconds(200);
            });

            var sw = Stopwatch.StartNew();
            var result = await client.GetAsync("01001000");

            Assert.Equal(CepStatus.Failed, result.Status);
            Assert.Contains("200", result.ErrorMessage);
            Assert.True(sw.ElapsedMilliseconds < 3000);
            await WaitUntil(() => transport.Canceled.Contains(Hosts.ViaCep));
        }

        [Fact]
        public async Task UserCancellation_ProducesCanceledTask()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 10000);
            var client = Create(transport);

            using (var cts = new CancellationTokenSource(100))
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync("01001000", cts.Token));
            }
        }

        [Fact]
        public async Task Cache_ReturnsIsolatedCopies()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe);
            var client = Create(transport, o => o.Cache = new MemoryCepCache());

            var first = await client.GetAsync("01001000");
            first.Data!.Logradouro = "alterado";

            var second = await client.GetAsync("01001-000");

            Assert.True(second.FromCache);
            Assert.Equal("Praça da Sé", second.Data!.Logradouro);
            Assert.Single(transport.Calls);
        }

        [Fact]
        public void SyncApi_DoesNotDeadlockUnderSingleThreadedContext()
        {
            var transport = new FakeTransport().Respond(Hosts.ViaCep, 200, Bodies.ViaCepSe, delayMs: 20);
            var client = Create(transport);
            CepResult? result = null;

            var thread = new Thread(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new BlockingContext());
                result = client.Get("01001000");
            });
            thread.Start();

            Assert.True(thread.Join(5000), "Get() travou.");
            Assert.True(result!.Success);
        }

        [Fact]
        public async Task GetFromProvider_UsesOnlyThatProvider()
        {
            var transport = new FakeTransport().Respond(Hosts.OpenCep, 200, Bodies.OpenCepSe);
            var client = Create(transport);

            var result = await client.GetFromProviderAsync("01001000", "opencep");

            Assert.Equal("OpenCEP", result.Provider);
            Assert.Equal(new[] { Hosts.OpenCep }, transport.Calls.ToArray());
            Assert.Throws<ArgumentException>(() => client.GetFromProvider("01001000", "nope"));
        }

        [Fact]
        public void Options_RejectDuplicateProviders()
        {
            var options = new CepClientOptions();
            options.Providers.Add(new ViaCepProvider());
            Assert.Throws<ArgumentException>(() => new CepClient(options, new FakeTransport()));
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            var sw = Stopwatch.StartNew();
            while (!condition())
            {
                if (sw.ElapsedMilliseconds > 3000) throw new TimeoutException("Condição não atingida.");
                await Task.Delay(10);
            }
        }

        /// <summary>Simula um contexto de UI: continuações postadas nunca executam enquanto a thread está bloqueada.</summary>
        private sealed class BlockingContext : SynchronizationContext
        {
            public override void Post(SendOrPostCallback d, object? state)
            {
            }
        }
    }
}
