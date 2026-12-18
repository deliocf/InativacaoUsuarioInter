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
internal sealed class DetalheModel(VerificadorSaude verificador, VerificacaoBaseUsuarios baseUsuarios, PipelineDestino pipeline) : PageModel
{
    public bool Destino { get; private set; }

    public bool BaseUsuarios { get; private set; }

    public bool Auditoria { get; private set; }

    public string Circuito { get; private set; } = string.Empty;

    public string Rotulo(bool disponivel) => disponivel ? "Disponível" : "Indisponível";

    public async Task OnGetAsync(CancellationToken cancelamento)
    {
        Destino = verificador.DestinoGravavel();
        Auditoria = verificador.AuditoriaDisponivel();
        BaseUsuarios = await baseUsuarios.DisponivelAsync(cancelamento);
        Circuito = pipeline.EstadoCircuito switch
        {
            CircuitState.Closed => "Fechado",
            CircuitState.HalfOpen => "Meio aberto",
            _ => "Aberto",
        };
    }
}
