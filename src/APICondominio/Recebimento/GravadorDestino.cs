using System.Security.Cryptography;
using System.Text;
using APICondominio.Configuracao;
using APICondominio.Resiliencia;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>Resultado da gravação: <paramref name="Sha256"/> é o hash do conteúdo enviado (nulo se não calculado).</summary>
public sealed record ResultadoGravacao(ResultadoRecebimento Resultado, string NomeFinal, string? Sha256, string? Codigo);

/// <summary>Gravação atômica e idempotente na pasta de destino, compartilhada pela integração e pelo upload.</summary>
public interface IGravadorDestino
{
    /// <summary>Integração: grava <paramref name="dados"/> em UTF-8 sem BOM (FR-005).</summary>
    Task<ResultadoGravacao> GravarTextoAsync(string nomeFinal, string dados, CancellationToken cancelamento);

    /// <summary>Upload: grava os bytes recebidos sem conversão (FR-014).</summary>
    Task<ResultadoGravacao> GravarBytesAsync(string nomeFinal, Stream conteudo, long tamanho, CancellationToken cancelamento);
}

/// <summary>
/// Research R-06: confere a raiz → caminho rápido pelo hash se o final existe → grava <c>&lt;guid&gt;.apicondominio.tmp</c>
/// com <c>WriteThrough</c> e <c>Flush(true)</c> → <c>File.Move</c> sem sobrescrita (a exclusão mútua entre requisições e
/// processos) → apaga o temporário em qualquer falha. Nunca sobrescreve e nunca expõe arquivo parcial (FR-008, FR-009).
/// </summary>
internal sealed partial class GravadorDestino(
    IOptions<InputFolderOptions> entrada,
    PipelineDestino pipeline,
    IPontoFalhaApi pontoFalha,
    ILogger<GravadorDestino> logger) : IGravadorDestino
{
    public const string SufixoTemporario = ".apicondominio.tmp";

    private static readonly UTF8Encoding Utf8SemBom = new(encoderShouldEmitUTF8Identifier: false);

    public Task<ResultadoGravacao> GravarTextoAsync(string nomeFinal, string dados, CancellationToken cancelamento) =>
        GravarAsync(nomeFinal, Utf8SemBom.GetBytes(dados), cancelamento);

    public async Task<ResultadoGravacao> GravarBytesAsync(string nomeFinal, Stream conteudo, long tamanho, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(conteudo);
        using var memoria = new MemoryStream(checked((int)Math.Max(0, tamanho)));
        await conteudo.CopyToAsync(memoria, cancelamento);
        return await GravarAsync(nomeFinal, memoria.ToArray(), cancelamento);
    }

    private async Task<ResultadoGravacao> GravarAsync(string nomeFinal, byte[] conteudo, CancellationToken cancelamento)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(conteudo));
        using var atividade = Instrumentacao.Iniciar("destino.gravar");
        atividade?.SetTag(Instrumentacao.Atributos.Arquivo, nomeFinal);
        atividade?.SetTag(Instrumentacao.Atributos.ChaveIdempotencia, hash);

        var raiz = Path.GetFullPath(entrada.Value.Path!);
        var final = Path.GetFullPath(Path.Combine(raiz, nomeFinal));
        if (!DentroDaRaiz(final, raiz))
        {
            // Segunda barreira contra travessia de caminho (R-07 é a primeira).
            atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, ResultadoRecebimento.Invalido.Texto());
            return new ResultadoGravacao(ResultadoRecebimento.Invalido, nomeFinal, null, CodigosRecebimento.NomeInvalido);
        }

        try
        {
            var resultado = await pipeline.ExecutarAsync(ct => GravarUmaVezAsync(raiz, final, conteudo, hash, ct), cancelamento);
            atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, resultado.Texto());
            return new ResultadoGravacao(
                resultado, nomeFinal, hash, resultado == ResultadoRecebimento.Conflito ? CodigosRecebimento.Conflito : null);
        }
        catch (Exception excecao) when (excecao is not InterrupcaoSimuladaApiException
            && !(excecao is OperationCanceledException && cancelamento.IsCancellationRequested))
        {
            var (resultado, codigo) = PipelineDestino.Classificar(excecao);
            atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, codigo);
            LogFalhaGravacao(logger, nomeFinal, excecao.GetType().Name, excecao.HResult & 0xFFFF, codigo);
            return new ResultadoGravacao(resultado, nomeFinal, hash, codigo);
        }
    }

    private async ValueTask<ResultadoRecebimento> GravarUmaVezAsync(
        string raiz, string final, byte[] conteudo, string hash, CancellationToken cancelamento)
    {
        if (Existe(final))
        {
            return await CompararAsync(final, hash, cancelamento);
        }

        var temporario = Path.Combine(raiz, Guid.NewGuid().ToString("N") + SufixoTemporario);
        try
        {
            await using (var escrita = new FileStream(
                temporario, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await escrita.WriteAsync(conteudo, cancelamento);
                escrita.Flush(flushToDisk: true);
            }

            pontoFalha.Atingido(PontoFalhaApi.AposTemporario);
            try
            {
                File.Move(temporario, final, overwrite: false);
                return ResultadoRecebimento.Criado;
            }
            catch (IOException) when (Existe(final))
            {
                // Outra requisição (ou processo) criou o nome final primeiro: o resultado sai da comparação.
                ApagarTemporario(temporario);
                return await CompararAsync(final, hash, cancelamento);
            }
        }
        catch (Exception excecao) when (excecao is not InterrupcaoSimuladaApiException)
        {
            // Queda simulada deixa o temporário no disco, como uma queda real (removido pela LimpezaTemporarios).
            ApagarTemporario(temporario);
            throw;
        }
    }

    private async Task<ResultadoRecebimento> CompararAsync(string final, string hash, CancellationToken cancelamento)
    {
        if (new FileInfo(final).LinkTarget is not null)
        {
            // Link simbólico ou ponto de reparse: nunca é lido nem substituído.
            LogLinkNoDestino(logger, Path.GetFileName(final));
            return ResultadoRecebimento.Conflito;
        }

        await using var leitura = new FileStream(final, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        var existente = Convert.ToHexStringLower(await SHA256.HashDataAsync(leitura, cancelamento));
        return string.Equals(existente, hash, StringComparison.Ordinal) ? ResultadoRecebimento.Identico : ResultadoRecebimento.Conflito;
    }

    private static bool Existe(string caminho)
    {
        var info = new FileInfo(caminho);
        return info.Exists || info.LinkTarget is not null;
    }

    private static bool DentroDaRaiz(string final, string raiz)
    {
        var prefixo = Path.TrimEndingDirectorySeparator(raiz) + Path.DirectorySeparatorChar;
        var comparacao = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return final.StartsWith(prefixo, comparacao) && final.Length > prefixo.Length;
    }

    private void ApagarTemporario(string temporario)
    {
        try
        {
            if (File.Exists(temporario))
            {
                File.Delete(temporario);
            }
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            // A limpeza periódica remove o que sobrar.
            LogTemporarioNaoRemovido(logger, Path.GetFileName(temporario), excecao.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha ao gravar {Arquivo} no destino ({Tipo}, código {Codigo}); resposta {Resultado}.")]
    private static partial void LogFalhaGravacao(ILogger logger, string arquivo, string tipo, int codigo, string resultado);

    [LoggerMessage(Level = LogLevel.Warning, Message = "O nome {Arquivo} no destino é um link simbólico ou ponto de reparse; tratado como conflito sem leitura.")]
    private static partial void LogLinkNoDestino(ILogger logger, string arquivo);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Temporário {Arquivo} não removido ({Tipo}); a limpeza periódica o removerá.")]
    private static partial void LogTemporarioNaoRemovido(ILogger logger, string arquivo, string tipo);
}
