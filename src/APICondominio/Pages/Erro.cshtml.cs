using APICondominio.Telemetria;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace APICondominio.Pages;

/// <summary><c>/Erro</c>: mensagem genérica com a correlação (no upload, a do span <c>recebimento.upload</c>, T120), sem detalhe de exceção.</summary>
[IgnoreAntiforgeryToken]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ErroModel : PageModel
{
    public string Correlacao { get; private set; } = string.Empty;

    public void OnGet() => Correlacao = CorrelacaoRequisicao.Obter(HttpContext);

    public void OnPost() => OnGet();
}
