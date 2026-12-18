using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace GetCEP.Providers
{
    /// <summary>
    /// Leitor JSON mínimo que "achata" o documento em pares chave/valor.
    /// Objetos aninhados usam ponto (<c>ibge.city</c>) e arrays usam índice (<c>errors[0].message</c>).
    /// Valores <c>null</c> são ignorados; números e booleanos são mantidos como texto.
    /// </summary>
    public sealed class JsonFields
    {
        private const int MaxDepth = 32;
        private readonly Dictionary<string, string> _values;

        private JsonFields(Dictionary<string, string> values)
        {
            _values = values;
        }

        /// <summary>Quantidade de valores lidos.</summary>
        public int Count => _values.Count;

        /// <summary>Retorna o valor da chave ou <c>null</c>.</summary>
        public string? this[string key] => _values.TryGetValue(key, out var v) ? v : null;

        /// <summary>Tenta obter o valor da chave.</summary>
        public bool TryGetValue(string key, out string value)
        {
            if (_values.TryGetValue(key, out var v))
            {
                value = v;
                return true;
            }
            value = string.Empty;
            return false;
        }

        /// <summary>Indica se a chave existe (com valor diferente de <c>null</c>).</summary>
        public bool Contains(string key) => _values.ContainsKey(key);

        /// <summary>Retorna o valor da chave ou <see cref="string.Empty"/>.</summary>
        public string Get(string key) => _values.TryGetValue(key, out var v) ? v : string.Empty;

        /// <summary>Retorna o valor numérico (cultura invariante) da chave ou <c>null</c>.</summary>
        public double? GetDouble(string key)
        {
            if (!_values.TryGetValue(key, out var v) || v.Length == 0) return null;
            return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : (double?)null;
        }

        /// <summary>Lê um documento JSON.</summary>
        /// <exception cref="FormatException">O conteúdo não é JSON válido.</exception>
        public static JsonFields Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            var parser = new Parser(json);
            return new JsonFields(parser.ParseDocument());
        }

        private struct Parser
        {
            private readonly string _s;
            private readonly Dictionary<string, string> _values;
            private readonly StringBuilder _sb;
            private int _pos;

            public Parser(string s)
            {
                _s = s;
                _pos = 0;
                _values = new Dictionary<string, string>(16, StringComparer.Ordinal);
                _sb = new StringBuilder(64);
            }

            public Dictionary<string, string> ParseDocument()
            {
                if (_s.Length > 0 && _s[0] == '\uFEFF') _pos = 1;
                SkipWs();
                ParseValue(string.Empty, 0);
                SkipWs();
                if (_pos != _s.Length) throw Error("conteúdo inesperado após o fim do documento");
                return _values;
            }

            private void ParseValue(string path, int depth)
            {
                if (depth > MaxDepth) throw Error("profundidade máxima excedida");
                if (_pos >= _s.Length) throw Error("fim inesperado");

                var c = _s[_pos];
                switch (c)
                {
                    case '{': ParseObject(path, depth); break;
                    case '[': ParseArray(path, depth); break;
                    case '"': Set(path, ParseString()); break;
                    case 't': Expect("true"); Set(path, "true"); break;
                    case 'f': Expect("false"); Set(path, "false"); break;
                    case 'n': Expect("null"); break;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) Set(path, ParseNumber());
                        else throw Error($"caractere inesperado '{c}'");
                        break;
                }
            }

            private void ParseObject(string path, int depth)
            {
                _pos++;
                SkipWs();
                if (Peek() == '}') { _pos++; return; }

                while (true)
                {
                    SkipWs();
                    if (Peek() != '"') throw Error("nome de propriedade esperado");
                    var name = ParseString();
                    SkipWs();
                    if (Peek() != ':') throw Error("':' esperado");
                    _pos++;
                    SkipWs();
                    ParseValue(path.Length == 0 ? name : string.Concat(path, ".", name), depth + 1);
                    SkipWs();
                    var c = Peek();
                    _pos++;
                    if (c == ',') continue;
                    if (c == '}') return;
                    throw Error("',' ou '}' esperado");
                }
            }

            private void ParseArray(string path, int depth)
            {
                _pos++;
                SkipWs();
                if (Peek() == ']') { _pos++; return; }

                var index = 0;
                while (true)
                {
                    SkipWs();
                    ParseValue(string.Concat(path, "[", index.ToString(CultureInfo.InvariantCulture), "]"), depth + 1);
                    index++;
                    SkipWs();
                    var c = Peek();
                    _pos++;
                    if (c == ',') continue;
                    if (c == ']') return;
                    throw Error("',' ou ']' esperado");
                }
            }

            private string ParseString()
            {
                _pos++; // "
                var start = _pos;

                // Caminho rápido: string sem escapes
                while (_pos < _s.Length)
                {
                    var c = _s[_pos];
                    if (c == '"')
                    {
                        var result = _s.Substring(start, _pos - start);
                        _pos++;
                        return result;
                    }
                    if (c == '\\') break;
                    _pos++;
                }

                _sb.Length = 0;
                _sb.Append(_s, start, _pos - start);
                while (_pos < _s.Length)
                {
                    var c = _s[_pos++];
                    if (c == '"') return _sb.ToString();
                    if (c != '\\')
                    {
                        _sb.Append(c);
                        continue;
                    }

                    if (_pos >= _s.Length) break;
                    var e = _s[_pos++];
                    switch (e)
                    {
                        case '"': _sb.Append('"'); break;
                        case '\\': _sb.Append('\\'); break;
                        case '/': _sb.Append('/'); break;
                        case 'b': _sb.Append('\b'); break;
                        case 'f': _sb.Append('\f'); break;
                        case 'n': _sb.Append('\n'); break;
                        case 'r': _sb.Append('\r'); break;
                        case 't': _sb.Append('\t'); break;
                        case 'u':
                            if (_pos + 4 > _s.Length) throw Error("escape \\u incompleto");
                            var code = 0;
                            for (var i = 0; i < 4; i++)
                            {
                                var h = _s[_pos++];
                                int v;
                                if (h >= '0' && h <= '9') v = h - '0';
                                else if (h >= 'a' && h <= 'f') v = h - 'a' + 10;
                                else if (h >= 'A' && h <= 'F') v = h - 'A' + 10;
                                else throw Error("escape \\u inválido");
                                code = (code << 4) | v;
                            }
                            _sb.Append((char)code);
                            break;
                        default:
                            throw Error($"escape inválido '\\{e}'");
                    }
                }
                throw Error("string não terminada");
            }

            private string ParseNumber()
            {
                var start = _pos;
                while (_pos < _s.Length)
                {
                    var c = _s[_pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') _pos++;
                    else break;
                }
                return _s.Substring(start, _pos - start);
            }

            private void Expect(string literal)
            {
                if (string.CompareOrdinal(_s, _pos, literal, 0, literal.Length) != 0)
                    throw Error("literal inválido");
                _pos += literal.Length;
            }

            private void Set(string path, string value) => _values[path] = value;

            private char Peek() => _pos < _s.Length ? _s[_pos] : '\0';

            private void SkipWs()
            {
                while (_pos < _s.Length)
                {
                    var c = _s[_pos];
                    if (c == ' ' || c == '\n' || c == '\r' || c == '\t') _pos++;
                    else break;
                }
            }

            private FormatException Error(string message) =>
                new FormatException($"JSON inválido na posição {_pos}: {message}.");
        }
    }
}
