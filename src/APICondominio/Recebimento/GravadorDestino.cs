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
            Marcar(atividade, ResultadoRecebimento.Invalido, ResultadoRecebimento.Invalido.Texto(), tentativas: 0);
            return new ResultadoGravacao(ResultadoRecebimento.Invalido, nomeFinal, null, CodigosRecebimento.NomeInvalido);
        }

        // Princípio IV (T095): o span da chamada ao sistema de arquivos leva resultado e número de tentativas do pipeline.
        var tentativas = 0;
        try
        {
            var resultado = await pipeline.ExecutarAsync(
                ct =>
                {
                    tentativas++;
                    return GravarUmaVezAsync(raiz, final, conteudo, hash, ct);
                },
                cancelamento);
            Marcar(atividade, resultado, resultado.Texto(), tentativas);
            var codigo = resultado switch
            {
                ResultadoRecebimento.Conflito => CodigosRecebimento.Conflito,
                ResultadoRecebimento.Invalido => CodigosRecebimento.NomeInvalido,
                _ => null,
            };
            return new ResultadoGravacao(resultado, nomeFinal, hash, codigo);
        }
        catch (Exception excecao) when (excecao is not InterrupcaoSimuladaApiException
            && !(excecao is OperationCanceledException && cancelamento.IsCancellationRequested))
        {
            var (resultado, codigo) = PipelineDestino.Classificar(excecao);
            Marcar(atividade, resultado, codigo, tentativas);
            LogFalhaGravacao(logger, nomeFinal, excecao.GetType().Name, excecao.HResult & 0xFFFF, codigo);
            return new ResultadoGravacao(resultado, nomeFinal, hash, codigo);
        }
        catch (Exception)
        {
            // Queda (simulada) ou cancelamento da requisição: o span também leva resultado e tentativas (T106).
            Marcar(atividade, ResultadoRecebimento.Falha, CodigosRecebimento.ErroInterno, tentativas);
            throw;
        }
    }

    /// <summary>
    /// Uma tentativa de gravação. Toda a E/S no destino (abertura, escrita, <c>Flush</c>, <c>Move</c>, leitura para
    /// comparação, consultas e a limpeza depois de uma falha), que num compartilhamento parado pode travar, roda fora da
    /// requisição e é aguardada até o timeout da tentativa (T110, T117, Princípio II). Um trabalho abandonado nunca publica o nome final se ainda não
    /// tinha começado o <c>Move</c>: ele confere o cancelamento antes e apaga o próprio temporário. Só um <c>Move</c> já
    /// iniciado pode concluir depois da resposta 503; nesse caso o reenvio recebe 200 <c>IDENTICO</c> (sem perda nem
    /// duplicata), e o arquivo nunca é apagado depois de publicado.
    /// </summary>
    private async ValueTask<ResultadoRecebimento> GravarUmaVezAsync(
        string raiz, string final, byte[] conteudo, string hash, CancellationToken cancelamento)
    {
        if (await LimitadoAsync(() => Existe(final), cancelamento))
        {
            return await CompararAsync(final, hash, cancelamento);
        }

        var temporario = Path.Combine(raiz, Guid.NewGuid().ToString("N") + SufixoTemporario);
        FileStream? escrita = null;
        Task? escrevendo = null;
        var abandonado = false;
        try
        {
            escrita = await LimitadoAsync(
                () => new FileStream(
                    temporario, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough),
                cancelamento,
                descartarSeAbandonado: aberto =>
                {
                    aberto.Dispose();
                    ApagarTemporario(temporario);
                });
            var destino = escrita;
            escrevendo = Task.Run(() => destino.WriteAsync(conteudo, cancelamento).AsTask(), CancellationToken.None);
            await escrevendo.WaitAsync(cancelamento);
            await pontoFalha.AtingidoAsync(PontoFalhaApi.DuranteEscrita, cancelamento);
            cancelamento.ThrowIfCancellationRequested();

            // Daqui em diante o arquivo aberto pertence ao trabalho de conclusão (Flush, fechamento e Move).
            escrita = null;
            var conclusao = Task.Run(() => Concluir(destino, temporario, final, cancelamento), CancellationToken.None);
            bool criado;
            try
            {
                criado = await conclusao.WaitAsync(cancelamento);
            }
            catch (OperationCanceledException) when (cancelamento.IsCancellationRequested && !conclusao.IsCompleted)
            {
                abandonado = true;
                Observar(conclusao);
                throw;
            }

            return criado ? ResultadoRecebimento.Criado : await CompararAsync(final, hash, cancelamento);
        }
        catch (Exception excecao) when (excecao is not InterrupcaoSimuladaApiException)
        {
            // Queda simulada deixa o temporário no disco, como uma queda real (removido pela LimpezaTemporarios). Um
            // trabalho abandonado cuida do próprio temporário.
            if (!abandonado)
            {
                await DescartarAsync(escrita, escrevendo, temporario, cancelamento);
            }

            throw;
        }
    }

    /// <summary>
    /// <c>Flush</c> até o disco, fechamento e <c>Move</c> para o nome final (síncronos). Verdadeiro se criou o nome final;
    /// falso se outra requisição o criou primeiro (o resultado sai da comparação).
    /// </summary>
    private bool Concluir(FileStream escrita, string temporario, string final, CancellationToken cancelamento)
    {
        using (escrita)
        {
            escrita.Flush(flushToDisk: true);
        }

        pontoFalha.Atingido(PontoFalhaApi.AposTemporario);
        if (cancelamento.IsCancellationRequested)
        {
            // A tentativa já respondeu (ou vai responder) 503: o nome final não pode aparecer.
            ApagarTemporario(temporario);
            cancelamento.ThrowIfCancellationRequested();
        }

        try
        {
            File.Move(temporario, final, overwrite: false);
            return true;
        }
        catch (IOException) when (Existe(final))
        {
            // Outra requisição (ou processo) criou o nome final primeiro.
            ApagarTemporario(temporario);
            return false;
        }
    }

    private async Task<ResultadoRecebimento> CompararAsync(string final, string hash, CancellationToken cancelamento)
    {
        if (await LimitadoAsync(() => new FileInfo(final).LinkTarget is not null, cancelamento))
        {
            // Link simbólico ou ponto de reparse: nunca é lido nem substituído; o nome é recusado (FR-004: 400, T086).
            LogLinkNoDestino(logger, Path.GetFileName(final));
            return ResultadoRecebimento.Invalido;
        }

        // Abertura, leitura e fechamento pertencem ao mesmo trabalho: abandonado, ele fecha o próprio arquivo (T117).
        var calculo = Task.Run(
            async () =>
            {
                await using var leitura = new FileStream(
                    final, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
                return Convert.ToHexStringLower(await SHA256.HashDataAsync(leitura, cancelamento));
            },
            CancellationToken.None);
        string existente;
        try
        {
            existente = await calculo.WaitAsync(cancelamento);
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested && !calculo.IsCompleted)
        {
            Observar(calculo);
            throw;
        }

        return string.Equals(existente, hash, StringComparison.Ordinal) ? ResultadoRecebimento.Identico : ResultadoRecebimento.Conflito;
    }

    /// <summary>
    /// Limpeza de melhor esforço depois de uma falha (T117): espera a escrita pendente, fecha o arquivo e apaga o
    /// temporário, fora da requisição e só até o timeout da tentativa. Esgotado o prazo, a limpeza segue sozinha e a falha
    /// original é respondida na hora; o que sobrar sai na <see cref="LimpezaTemporarios"/>. Nunca toca no nome final.
    /// </summary>
    private async Task DescartarAsync(FileStream? escrita, Task? escrevendo, string temporario, CancellationToken cancelamento)
    {
        var limpeza = Task.Run(
            async () =>
            {
                if (escrevendo is not null)
                {
                    await escrevendo.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                try
                {
                    // Fechar descarrega o buffer no destino e pode falhar pelo mesmo motivo da gravação.
                    escrita?.Dispose();
                }
                catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
                {
                    LogTemporarioNaoFechado(logger, Path.GetFileName(temporario), excecao.GetType().Name);
                }

                ApagarTemporario(temporario);
            },
            CancellationToken.None);
        try
        {
            await limpeza.WaitAsync(cancelamento);
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested)
        {
            Observar(limpeza);
        }
    }

    /// <summary>
    /// Executa uma chamada síncrona de E/S fora da requisição e a aguarda até o cancelamento (timeout da tentativa).
    /// Abandonada, a chamada segue até terminar; o resultado, se houver, vai para <paramref name="descartarSeAbandonado"/>.
    /// </summary>
    private static async Task<T> LimitadoAsync<T>(Func<T> operacao, CancellationToken cancelamento, Action<T>? descartarSeAbandonado = null)
    {
        cancelamento.ThrowIfCancellationRequested();
        var tarefa = Task.Run(operacao, CancellationToken.None);
        try
        {
            return await tarefa.WaitAsync(cancelamento);
        }
        catch (OperationCanceledException) when (cancelamento.IsCancellationRequested && !tarefa.IsCompleted)
        {
            _ = tarefa.ContinueWith(
                t =>
                {
                    if (t.IsCompletedSuccessfully)
                    {
                        descartarSeAbandonado?.Invoke(t.Result);
                    }
                    else
                    {
                        _ = t.Exception;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>Observa a exceção de um trabalho abandonado (ele mesmo já limpou o que era seu).</summary>
    private static void Observar(Task tarefa) =>
        _ = tarefa.ContinueWith(
            static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private static void Marcar(System.Diagnostics.Activity? atividade, ResultadoRecebimento resultado, string detalhe, int tentativas)
    {
        atividade?.SetTag(Instrumentacao.Atributos.Resultado, Instrumentacao.Classe(resultado.StatusHttp()));
        atividade?.SetTag(Instrumentacao.Atributos.Tentativa, tentativas);
        atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, detalhe);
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
            pontoFalha.Atingido(PontoFalhaApi.AntesLimpeza);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "O nome {Arquivo} no destino é um link simbólico ou ponto de reparse; nome recusado (NOME_INVALIDO) sem leitura.")]
    private static partial void LogLinkNoDestino(ILogger logger, string arquivo);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Falha ao fechar o temporário {Arquivo} ({Tipo}) depois de uma gravação sem sucesso.")]
    private static partial void LogTemporarioNaoFechado(ILogger logger, string arquivo, string tipo);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Temporário {Arquivo} não removido ({Tipo}); a limpeza periódica o removerá.")]
    private static partial void LogTemporarioNaoRemovido(ILogger logger, string arquivo, string tipo);
}
