using APICondominio.Configuracao;
using APICondominio.Recebimento;
using Microsoft.Extensions.Options;

namespace APICondominio.Saude;

/// <summary>Verificações de saúde compartilhadas por <c>GET /saude</c> e pela página <c>/saude/detalhe</c>.</summary>
internal sealed class VerificadorSaude(
    IOptions<InputFolderOptions> entrada,
    IOptions<ArmazenamentoOptions> armazenamento,
    IEnumerable<IVerificacaoSaudeAdicional> adicionais)
{
    /// <summary>Destino gravável: cria e apaga um <c>&lt;guid&gt;.apicondominio.tmp</c> em <c>InputFolder:Path</c>.</summary>
    public bool DestinoGravavel()
    {
        var sonda = Path.Combine(entrada.Value.Path!, Guid.NewGuid().ToString("N") + GravadorDestino.SufixoTemporario);
        try
        {
            using (new FileStream(sonda, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Diretório da auditoria existe.</summary>
    public bool AuditoriaDisponivel() => Directory.Exists(armazenamento.Value.DiretorioLogs);

    public async Task<bool> DisponivelAsync(CancellationToken cancelamento)
    {
        if (!DestinoGravavel() || !AuditoriaDisponivel())
        {
            return false;
        }

        foreach (var verificacao in adicionais)
        {
            if (!await verificacao.DisponivelAsync(cancelamento))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Verificação extra de <c>GET /saude</c> (ex.: abertura da base de usuários, US4).</summary>
internal interface IVerificacaoSaudeAdicional
{
    Task<bool> DisponivelAsync(CancellationToken cancelamento);
}

/// <summary>
/// <c>GET /saude</c> anônimo (contracts/api-arquivos.md, "Saúde"): 200 <c>{"status":"ok"}</c> ou 503
/// <c>{"status":"indisponivel"}</c>, sem detalhes, porque a aplicação está publicada na internet (research R-12).
/// </summary>
internal static class EndpointSaude
{
    public static IEndpointRouteBuilder MapearSaude(this IEndpointRouteBuilder rotas)
    {
        rotas.MapGet("/saude", async (VerificadorSaude verificador, CancellationToken cancelamento) =>
                await verificador.DisponivelAsync(cancelamento)
                    ? Results.Json(new { status = "ok" })
                    : Results.Json(new { status = "indisponivel" }, statusCode: StatusCodes.Status503ServiceUnavailable))
            .AllowAnonymous()
            .DisableAntiforgery();
        return rotas;
    }
}
