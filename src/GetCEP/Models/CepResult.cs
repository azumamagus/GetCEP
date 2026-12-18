using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace GetCEP
{
    /// <summary>Situação final de uma consulta.</summary>
    public enum CepStatus
    {
        /// <summary>Endereço encontrado.</summary>
        Success,

        /// <summary>Nenhum provedor encontrou o CEP.</summary>
        NotFound,

        /// <summary>O CEP informado não tem formato válido (8 dígitos). Nenhuma requisição foi feita.</summary>
        InvalidCep,

        /// <summary>Todos os provedores falharam (rede, timeout, limite de requisições, resposta inválida...).</summary>
        Failed
    }

    /// <summary>Resultado de uma tentativa em um provedor.</summary>
    public enum AttemptStatus
    {
        /// <summary>O provedor retornou o endereço.</summary>
        Success,

        /// <summary>O provedor informou que o CEP não existe.</summary>
        NotFound,

        /// <summary>Erro de rede, HTTP 5xx ou resposta inválida.</summary>
        Failed,

        /// <summary>O provedor não respondeu dentro de <see cref="CepClientOptions.ProviderTimeout"/>.</summary>
        Timeout,

        /// <summary>O provedor recusou por excesso de requisições (HTTP 429).</summary>
        RateLimited
    }

    /// <summary>Registro de uma tentativa feita em um provedor.</summary>
    public sealed class ProviderAttempt
    {
        internal ProviderAttempt(string provider, AttemptStatus status, TimeSpan elapsed, string? errorMessage, Exception? exception)
        {
            Provider = provider;
            Status = status;
            Elapsed = elapsed;
            ErrorMessage = errorMessage;
            Exception = exception;
        }

        /// <summary>Nome do provedor.</summary>
        public string Provider { get; }

        /// <summary>Resultado da tentativa.</summary>
        public AttemptStatus Status { get; }

        /// <summary>Tempo gasto na tentativa.</summary>
        public TimeSpan Elapsed { get; }

        /// <summary>Mensagem de erro, quando houver.</summary>
        public string? ErrorMessage { get; }

        /// <summary>Exceção original, quando houver.</summary>
        public Exception? Exception { get; }

        /// <inheritdoc/>
        public override string ToString() =>
            $"{Provider}: {Status} ({(int)Elapsed.TotalMilliseconds} ms){(ErrorMessage == null ? string.Empty : " - " + ErrorMessage)}";
    }

    /// <summary>Resultado de uma consulta de CEP. Nunca lança exceção por falha de provedor.</summary>
    public sealed class CepResult
    {
        private static readonly IList<ProviderAttempt> NoAttempts = new ReadOnlyCollection<ProviderAttempt>(new ProviderAttempt[0]);

        private CepResult(CepStatus status, string cep, Endereco? data, string? errorMessage, IList<ProviderAttempt>? attempts, TimeSpan elapsed, bool fromCache)
        {
            Status = status;
            Cep = cep;
            Data = data;
            ErrorMessage = errorMessage;
            Attempts = attempts ?? NoAttempts;
            Elapsed = elapsed;
            FromCache = fromCache;
        }

        /// <summary>Indica se o endereço foi encontrado.</summary>
        public bool Success => Status == CepStatus.Success;

        /// <summary>Situação final da consulta.</summary>
        public CepStatus Status { get; }

        /// <summary>CEP consultado (somente dígitos quando válido).</summary>
        public string Cep { get; }

        /// <summary>Endereço encontrado (<c>null</c> quando <see cref="Success"/> é <c>false</c>).</summary>
        public Endereco? Data { get; }

        /// <summary>Nome do provedor que respondeu (ou <c>null</c>).</summary>
        public string? Provider => Data?.Provedor;

        /// <summary>Mensagem de erro (<c>null</c> em caso de sucesso).</summary>
        public string? ErrorMessage { get; }

        /// <summary>Tentativas realizadas, na ordem em que terminaram.</summary>
        public IList<ProviderAttempt> Attempts { get; }

        /// <summary>Tempo total da consulta.</summary>
        public TimeSpan Elapsed { get; }

        /// <summary>Indica se o resultado veio do cache.</summary>
        public bool FromCache { get; }

        /// <summary>
        /// Retorna o endereço ou lança <see cref="CepException"/> quando a consulta não teve sucesso.
        /// </summary>
        public Endereco EnsureSuccess()
        {
            if (Data == null || !Success)
                throw new CepException(this);
            return Data;
        }

        /// <inheritdoc/>
        public override string ToString() => Success ? Data!.ToString() : $"{Status}: {ErrorMessage}";

        /// <summary>Cópia com <see cref="Data"/> independente (cada chamador pode alterar o seu endereço sem afetar os demais).</summary>
        internal CepResult WithClonedData() =>
            Data == null ? this : new CepResult(Status, Cep, Data.Clone(), ErrorMessage, Attempts, Elapsed, FromCache);

        internal static CepResult NotFoundFromCache(string cep) =>
            new CepResult(CepStatus.NotFound, cep, null, $"CEP {CepUtil.Format(cep)} não encontrado.", null, TimeSpan.Zero, true);

        internal static CepResult Found(string cep, Endereco data, IList<ProviderAttempt> attempts, TimeSpan elapsed) =>
            new CepResult(CepStatus.Success, cep, data, null, attempts, elapsed, false);

        internal static CepResult FromCacheHit(string cep, Endereco data) =>
            new CepResult(CepStatus.Success, cep, data, null, null, TimeSpan.Zero, true);

        internal static CepResult NotFound(string cep, IList<ProviderAttempt> attempts, TimeSpan elapsed) =>
            new CepResult(CepStatus.NotFound, cep, null, $"CEP {CepUtil.Format(cep)} não encontrado.", attempts, elapsed, false);

        internal static CepResult Invalid(string? cep) =>
            new CepResult(CepStatus.InvalidCep, cep ?? string.Empty, null, "CEP inválido. Informe 8 dígitos (ex.: 01001-000 ou 01001000).", null, TimeSpan.Zero, false);

        internal static CepResult Failed(string cep, string message, IList<ProviderAttempt> attempts, TimeSpan elapsed) =>
            new CepResult(CepStatus.Failed, cep, null, message, attempts, elapsed, false);
    }

    /// <summary>Exceção lançada por <see cref="CepResult.EnsureSuccess"/>.</summary>
    public class CepException : Exception
    {
        /// <summary>Cria a exceção a partir do resultado da consulta.</summary>
        public CepException(CepResult result) : base(result.ErrorMessage ?? result.Status.ToString())
        {
            Result = result;
        }

        /// <summary>Resultado completo da consulta, incluindo as tentativas.</summary>
        public CepResult Result { get; }

        /// <summary>Situação final da consulta.</summary>
        public CepStatus Status => Result.Status;
    }
}
