using APICondominio.Identidade;
using APICondominio.Resiliencia;
using APICondominio.Saude;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Polly.CircuitBreaker;

namespace APICondominio.Pages.Saude;

/// <summary>
/// <c>/saude/detalhe</c> (T066): estado do destino, da base de usuários, da auditoria e do circuito <c>destino</c>. Só
/// autenticado e sem troca pendente; o <c>GET /saude</c> anônimo não mostra detalhes (research R-12).
/// </summary>
internal sealed class DetalheModel(
    VerificadorDados dados, VerificadorDestino destino, VerificacaoBaseUsuarios baseUsuarios, PipelineDestino pipeline) : PageModel
{
    public bool Destino { get; private set; }

    public bool BaseUsuarios { get; private set; }

    public bool Auditoria { get; private set; }

    public string Circuito { get; private set; } = string.Empty;

    public string Rotulo(bool disponivel) => disponivel ? "Disponível" : "Indisponível";

    public async Task OnGetAsync(CancellationToken cancelamento)
    {
        // Juntas, para que a página caiba num único prazo quando mais de um volume está parado (T133).
        var gravavel = destino.GravavelAsync(cancelamento);
        var auditoria = dados.AuditoriaExisteAsync(cancelamento);
        var consulta = baseUsuarios.DisponivelAsync(cancelamento);
        await Task.WhenAll(gravavel, auditoria, consulta);
        Destino = await gravavel;
        Auditoria = await auditoria;
        BaseUsuarios = await consulta;
        Circuito = pipeline.EstadoCircuito switch
        {
            CircuitState.Closed => "Fechado",
            CircuitState.HalfOpen => "Meio aberto",
            _ => "Aberto",
        };
    }
}
