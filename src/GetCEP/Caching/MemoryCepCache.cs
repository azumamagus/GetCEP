using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Internal;

namespace GetCEP
{
    /// <summary>
    /// Cache de endereços. Implemente para usar Redis, <c>IDistributedCache</c>, SQLite, banco de dados etc.
    /// Para caches síncronos (memória, arquivos locais) herde de <see cref="SyncCepCache"/>, que é mais simples e mais rápido.
    /// </summary>
    /// <remarks>
    /// Erros do cache nunca derrubam a consulta: se <see cref="GetAsync"/> falhar ou passar de
    /// <see cref="CepClientOptions.CacheTimeout"/>, a consulta segue pela rede. <see cref="SetAsync"/> é chamado sem aguardar
    /// (não adiciona latência à consulta) e suas falhas são ignoradas.
    /// </remarks>
    public interface ICepCache
    {
        /// <summary>Busca um endereço pelo CEP (8 dígitos). Retorne <c>null</c> quando não houver.</summary>
        /// <param name="cep">CEP normalizado (8 dígitos).</param>
        /// <param name="cancellationToken">Cancelado quando o chamador desiste ou o <see cref="CepClientOptions.CacheTimeout"/> expira.</param>
        Task<Endereco?> GetAsync(string cep, CancellationToken cancellationToken);

        /// <summary>Armazena um endereço. O cliente sempre envia uma cópia própria.</summary>
        Task SetAsync(string cep, Endereco endereco, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Base para caches síncronos: implemente apenas <see cref="TryGet"/> e <see cref="Set"/>.
    /// O <see cref="CepClient"/> chama esses métodos diretamente, sem alocar <see cref="Task"/>.
    /// </summary>
    public abstract class SyncCepCache : ICepCache
    {
        /// <summary>Busca um endereço pelo CEP (8 dígitos).</summary>
        public abstract bool TryGet(string cep, out Endereco? endereco);

        /// <summary>Armazena um endereço. O cliente sempre envia uma cópia própria.</summary>
        public abstract void Set(string cep, Endereco endereco);

        /// <inheritdoc/>
        public Task<Endereco?> GetAsync(string cep, CancellationToken cancellationToken)
        {
            try
            {
                return TransportHelpers.FromResult(TryGet(cep, out var endereco) ? endereco : null);
            }
            catch (Exception ex)
            {
                return TransportHelpers.FromException<Endereco?>(ex);
            }
        }

        /// <inheritdoc/>
        public Task SetAsync(string cep, Endereco endereco, CancellationToken cancellationToken)
        {
            try
            {
                Set(cep, endereco);
                return Completed;
            }
            catch (Exception ex)
            {
                return TransportHelpers.FromException<bool>(ex);
            }
        }

        private static readonly Task Completed = TransportHelpers.FromResult(true);
    }

    /// <summary>Cache em memória, thread-safe, LRU com expiração.</summary>
    public sealed class MemoryCepCache : SyncCepCache
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, LinkedListNode<Entry>> _map;
        private readonly LinkedList<Entry> _lru = new LinkedList<Entry>();
        private readonly int _capacity;
        private readonly long _ttlTicks;

        /// <summary>Cria o cache.</summary>
        /// <param name="capacity">Quantidade máxima de CEPs (padrão 1024).</param>
        /// <param name="timeToLive">Validade de cada item (padrão 24 h).</param>
        public MemoryCepCache(int capacity = 1024, TimeSpan? timeToLive = null)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            var ttl = timeToLive ?? TimeSpan.FromHours(24);
            if (ttl <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeToLive));

            _capacity = capacity;
            _ttlTicks = ttl.Ticks;
            _map = new Dictionary<string, LinkedListNode<Entry>>(Math.Min(capacity, 256), StringComparer.Ordinal);
        }

        /// <summary>Quantidade de itens no cache.</summary>
        public int Count
        {
            get { lock (_gate) return _map.Count; }
        }

        /// <inheritdoc/>
        public override bool TryGet(string cep, out Endereco? endereco)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(cep, out var node))
                {
                    if (node.Value.ExpiresAt > DateTime.UtcNow.Ticks)
                    {
                        _lru.Remove(node);
                        _lru.AddFirst(node);
                        endereco = node.Value.Endereco;
                        return true;
                    }

                    _lru.Remove(node);
                    _map.Remove(cep);
                }
            }

            endereco = null;
            return false;
        }

        /// <inheritdoc/>
        public override void Set(string cep, Endereco endereco)
        {
            if (cep == null) throw new ArgumentNullException(nameof(cep));
            if (endereco == null) throw new ArgumentNullException(nameof(endereco));

            var entry = new Entry(cep, endereco, DateTime.UtcNow.Ticks + _ttlTicks);
            lock (_gate)
            {
                if (_map.TryGetValue(cep, out var existing))
                {
                    _lru.Remove(existing);
                }
                else if (_map.Count >= _capacity)
                {
                    var last = _lru.Last!;
                    _lru.RemoveLast();
                    _map.Remove(last.Value.Cep);
                }

                _map[cep] = _lru.AddFirst(entry);
            }
        }

        /// <summary>Remove todos os itens.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _map.Clear();
                _lru.Clear();
            }
        }

        private sealed class Entry
        {
            public Entry(string cep, Endereco endereco, long expiresAt)
            {
                Cep = cep;
                Endereco = endereco;
                ExpiresAt = expiresAt;
            }

            public string Cep { get; }
            public Endereco Endereco { get; }
            public long ExpiresAt { get; }
        }
    }
}
