using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GetCEP.Providers;

namespace GetCEP.Internal
{
    /// <summary>Transporte HTTP. Lança <see cref="TimeoutException"/> em timeout e <see cref="OperationCanceledException"/> em cancelamento.</summary>
    internal interface IHttpTransport : IDisposable
    {
        Task<CepHttpResponse> SendAsync(CepProviderRequest request, TimeSpan timeout, CancellationToken cancellationToken);
    }

    internal static class TransportHelpers
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, false);

        /// <summary>Equivalente a Timeout.InfiniteTimeSpan (inexistente no .NET 4.0).</summary>
        public static readonly TimeSpan Infinite = TimeSpan.FromMilliseconds(-1);

        public static string Decode(byte[] bytes, int count, string? charset)
        {
            if (count == 0) return string.Empty;

            var offset = 0;
            if (count >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) offset = 3;

            var encoding = Utf8;
            if (!string.IsNullOrEmpty(charset) && charset!.IndexOf("utf-8", StringComparison.OrdinalIgnoreCase) < 0
                && charset.IndexOf("utf8", StringComparison.OrdinalIgnoreCase) < 0)
            {
                // ISO-8859-1 é nativo em todas as plataformas; windows-1252 cai nele (diferença irrelevante para endereços).
                if (charset.IndexOf("8859", StringComparison.OrdinalIgnoreCase) >= 0
                    || charset.IndexOf("latin", StringComparison.OrdinalIgnoreCase) >= 0
                    || charset.IndexOf("1252", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return Encoding.GetEncoding(28591).GetString(bytes, offset, count - offset);
                }
            }

            return encoding.GetString(bytes, offset, count - offset);
        }

        public static string? ExtractCharset(string? contentType)
        {
            if (string.IsNullOrEmpty(contentType)) return null;
            var idx = contentType!.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            var value = contentType.Substring(idx + 8);
            var end = value.IndexOf(';');
            if (end >= 0) value = value.Substring(0, end);
            return value.Trim().Trim('"');
        }

        public static TimeSpan? ParseRetryAfter(string? value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            if (int.TryParse(value, out var seconds)) return TimeSpan.FromSeconds(seconds);
            if (DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var date))
            {
                var delta = date - DateTimeOffset.UtcNow;
                return delta > TimeSpan.Zero ? delta : TimeSpan.Zero;
            }
            return null;
        }

        public static Task<T> FromException<T>(Exception exception)
        {
            var tcs = new TaskCompletionSource<T>();
            tcs.SetException(exception);
            return tcs.Task;
        }

        public static Task<T> FromResult<T>(T value)
        {
            var tcs = new TaskCompletionSource<T>();
            tcs.SetResult(value);
            return tcs.Task;
        }

        public static Exception Unwrap(Exception exception)
        {
            while (exception is AggregateException ae && ae.InnerExceptions.Count == 1 && ae.InnerException != null)
                exception = ae.InnerException;
            return exception;
        }
    }
}
