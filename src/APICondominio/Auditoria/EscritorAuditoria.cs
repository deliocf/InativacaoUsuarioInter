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
/// Research R-09: <c>&lt;DiretorioDados&gt;\Logs\log_recebimento.log</c>, somente acréscimo, um escritor por processo
/// (<see cref="SemaphoreSlim"/>), um único <c>Write</c> por linha seguido de <c>Flush(true)</c>, compartilhado para leitura.
/// </summary>
internal sealed class EscritorAuditoria(IOptions<ArmazenamentoOptions> armazenamento, TimeProvider relogio) : IEscritorAuditoria, IDisposable
{
    public const string NomeArquivo = "log_recebimento.log";
    public const int TamanhoMaximoCampo = 200;

    private static readonly UTF8Encoding Utf8SemBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly SemaphoreSlim _trava = new(1, 1);

    public string Caminho => Path.Combine(armazenamento.Value.DiretorioLogs, NomeArquivo);

    public async Task RegistrarAsync(LinhaAuditoria linha, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(linha);
        var bytes = Utf8SemBom.GetBytes(Formatar(linha, relogio.GetLocalNow()));
        await _trava.WaitAsync(cancelamento);
        try
        {
            Directory.CreateDirectory(armazenamento.Value.DiretorioLogs);
            await using var escrita = new FileStream(Caminho, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous);
            await escrita.WriteAsync(bytes, cancelamento);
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
