namespace APICondominio.Saude;

/// <summary>
/// Verificações de saúde. <c>GET /saude</c> (anônimo, na internet) só usa as verificações sem gravação e sem consulta
/// (<see cref="DisponivelSemGravacaoAsync"/>); a sonda de escrita e a consulta à base ficam em <c>/saude/detalhe</c>,
/// autenticada (research R-12, T084).
/// </summary>
internal sealed class VerificadorSaude(
    VerificadorDestino destino, VerificadorDados dados, IEnumerable<IVerificacaoSaudeAdicional> adicionais)
{
    /// <summary>
    /// <c>GET /saude</c>: destino e auditoria existem e as verificações extras passam, sem criar arquivo e sem consultar
    /// a base a cada requisição anônima. Destino (T118) ou volume de dados (T133) parado = indisponível no timeout; as
    /// verificações correm juntas, para que a resposta caiba num único prazo.
    /// </summary>
    public async Task<bool> DisponivelSemGravacaoAsync(CancellationToken cancelamento)
    {
        var resultados = await Task.WhenAll(
            adicionais.Select(verificacao => verificacao.DisponivelSemGravacaoAsync(cancelamento))
                .Prepend(dados.AuditoriaExisteAsync(cancelamento))
                .Prepend(destino.ExisteAsync(cancelamento)));
        return resultados.All(disponivel => disponivel);
    }
}

/// <summary>Verificação extra de <c>GET /saude</c>, sem gravação nem consulta (ex.: arquivo da base de usuários, US4).</summary>
internal interface IVerificacaoSaudeAdicional
{
    Task<bool> DisponivelSemGravacaoAsync(CancellationToken cancelamento);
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
                await verificador.DisponivelSemGravacaoAsync(cancelamento)
                    ? Results.Json(new { status = "ok" })
                    : Results.Json(new { status = "indisponivel" }, statusCode: StatusCodes.Status503ServiceUnavailable))
            .AllowAnonymous()
            .DisableAntiforgery();
        return rotas;
    }
}
