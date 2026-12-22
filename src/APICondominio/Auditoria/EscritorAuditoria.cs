using System.Diagnostics;
using System.Globalization;
using System.Text;
using APICondominio.Configuracao;
using APICondominio.Recebimento;
using Microsoft.Extensions.Options;

namespace APICondominio.Auditoria;

/// <summary>Uma tentativa de recebimento (data-model §2.3). Nunca contém token, senha ou conteúdo.</summary>
public sealed record LinhaAuditoria(CanalRecebimento Canal, string Ator, string? Arquivo, string? Sha256, ResultadoRecebimento Resultado)
{
    /// <summary>Integração: o ator é o IP da conexão (só aqui, nunca em telemetria).</summary>
    public static LinhaAuditoria Integracao(string? ip, string? arquivo, string? sha256, ResultadoRecebimento resultado) =>
        new(CanalRecebimento.Integracao, "origem=" + (string.IsNullOrWhiteSpace(ip) ? "-" : ip), arquivo, sha256, resultado);

    /// <summary>Upload: o ator é o nome do usuário autenticado.</summary>
    public static LinhaAuditoria Upload(string? usuario, string? arquivo, string? sha256, ResultadoRecebimento resultado) =>
        new(CanalRecebimento.Upload, "usuario=" + (string.IsNullOrWhiteSpace(usuario) ? "-" : usuario), arquivo, sha256, resultado);
}

/// <summary>Grava a auditoria de recebimentos (FR-031, contracts/auditoria-recebimento.md).</summary>
public interface IEscritorAuditoria
{
    /// <summary>Acrescenta e descarrega a linha. Lança exceção se não conseguir (o chamador decide o efeito).</summary>
    Task RegistrarAsync(LinhaAuditoria linha, CancellationToken cancelamento);
}

/// <summary>
/// A linha não foi confirmada no arquivo: fila cheia ou prazo esgotado (T129). É uma <see cref="IOException"/> para que os
/// chamadores a tratem como qualquer falha de gravação da auditoria.
/// </summary>
public sealed class AuditoriaIndisponivelException : IOException
{
    public AuditoriaIndisponivelException()
    {
    }

    public AuditoriaIndisponivelException(string message)
        : base(message)
    {
    }

    public AuditoriaIndisponivelException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Research R-09: <c>&lt;DiretorioDados&gt;\Logs\log_recebimento.log</c>, somente acréscimo, um escritor por processo
/// (<see cref="SemaphoreSlim"/>), um único <c>Write</c> por linha seguido de <c>Flush(true)</c>, compartilhado para leitura.
/// A fila tem teto (<c>Armazenamento:FilaMaximaAuditoria</c>), e cada linha, prazo
/// (<c>Armazenamento:TimeoutAuditoriaSegundos</c>): um disco parado prende uma thread, e não todas as respostas (T129).
/// Quem desiste na fila não grava nada; uma gravação já iniciada nunca é interrompida e só libera a vez quando termina, para
/// que nenhuma linha saia cortada ou misturada.
/// </summary>
internal sealed class EscritorAuditoria(IOptions<ArmazenamentoOptions> armazenamento, IPontoFalhaApi pontoFalha, TimeProvider relogio)
    : IEscritorAuditoria, IDisposable
{
    public const string NomeArquivo = "log_recebimento.log";
    public const int TamanhoMaximoCampo = 200;

    private static readonly UTF8Encoding Utf8SemBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly SemaphoreSlim _trava = new(1, 1);
    private int _pendentes;

    /// <summary>Linhas com alguém esperando, na fila ou em gravação.</summary>
    internal int Pendentes => Volatile.Read(ref _pendentes);

    public string Caminho => Path.Combine(armazenamento.Value.DiretorioLogs, NomeArquivo);

    public async Task RegistrarAsync(LinhaAuditoria linha, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(linha);
        var bytes = Utf8SemBom.GetBytes(Formatar(linha, relogio.GetLocalNow()));
        var prazo = TimeSpan.FromSeconds(armazenamento.Value.TimeoutAuditoriaSegundos);
        var inicio = Stopwatch.GetTimestamp();
        try
        {
            // A linha em gravação não ocupa lugar na fila.
            if (Interlocked.Increment(ref _pendentes) > armazenamento.Value.FilaMaximaAuditoria + 1)
            {
                throw new AuditoriaIndisponivelException("A fila da auditoria está cheia (Armazenamento:FilaMaximaAuditoria).");
            }

            if (!await _trava.WaitAsync(prazo, cancelamento))
            {
                throw PrazoEsgotado();
            }

            // A partir daqui quem libera a vez é a própria gravação, mesmo abandonada.
            var gravacao = Task.Run(() => Gravar(bytes), CancellationToken.None);
            var restante = prazo - Stopwatch.GetElapsedTime(inicio);
            await gravacao.WaitAsync(restante > TimeSpan.Zero ? restante : TimeSpan.Zero, cancelamento);
        }
        catch (TimeoutException)
        {
            throw PrazoEsgotado();
        }
        finally
        {
            Interlocked.Decrement(ref _pendentes);
        }
    }

    private static AuditoriaIndisponivelException PrazoEsgotado() =>
        new("A auditoria não foi gravada no prazo (Armazenamento:TimeoutAuditoriaSegundos).");

    private void Gravar(byte[] linha)
    {
        try
        {
            pontoFalha.Atingido(PontoFalhaApi.GravacaoAuditoria);
            Directory.CreateDirectory(armazenamento.Value.DiretorioLogs);

            // Sem buffer: a linha inteira vai ao arquivo numa única gravação.
            using var escrita = new FileStream(Caminho, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 0);
            escrita.Write(linha);
            escrita.Flush(flushToDisk: true);
        }
        finally
        {
            _trava.Release();
        }
    }

    /// <summary>Layout contratual: <c>data-hora | canal | ator | arquivo= | sha256= | resultado=</c> + CRLF.</summary>
    public static string Formatar(LinhaAuditoria linha, DateTimeOffset quando)
    {
        ArgumentNullException.ThrowIfNull(linha);
        var canal = linha.Canal == CanalRecebimento.Integracao ? "integracao" : "upload";
        var sha = string.IsNullOrEmpty(linha.Sha256) ? "-" : linha.Sha256;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{quando.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)} | {canal} | {Sanitizar(linha.Ator)} | arquivo={Sanitizar(linha.Arquivo)} | sha256={sha} | resultado={linha.Resultado.Texto()}\r\n");
    }

    /// <summary>Controles, <c>|</c>, CR e LF viram <c>_</c>; máximo de 200 caracteres; <c>-</c> quando ausente.</summary>
    public static string Sanitizar(string? valor)
    {
        if (string.IsNullOrEmpty(valor))
        {
            return "-";
        }

        var texto = valor.Length > TamanhoMaximoCampo ? valor[..TamanhoMaximoCampo] : valor;
        return string.Create(texto.Length, texto, static (destino, origem) =>
        {
            for (var i = 0; i < origem.Length; i++)
            {
                destino[i] = char.IsControl(origem[i]) || origem[i] == '|' ? '_' : origem[i];
            }
        });
    }

    public void Dispose() => _trava.Dispose();
}
