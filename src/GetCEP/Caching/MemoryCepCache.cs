using System;
using System.Collections.Generic;

namespace GetCEP
{
    /// <summary>Cache de endereços. Implemente para usar Redis, IMemoryCache, banco de dados etc.</summary>
    public interface ICepCache
    {
        /// <summary>Busca um endereço pelo CEP (8 dígitos).</summary>
        bool TryGet(string cep, out Endereco? endereco);

        /// <summary>Armazena um endereço. O cliente sempre envia uma cópia própria.</summary>
        void Set(string cep, Endereco endereco);
    }

    /// <summary>Cache em memória, thread-safe, LRU com expiração.</summary>
    public sealed class MemoryCepCache : ICepCache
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
        public bool TryGet(string cep, out Endereco? endereco)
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
        public void Set(string cep, Endereco endereco)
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
