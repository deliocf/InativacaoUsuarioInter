using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace APICondominio.Pages;

/// <summary><c>/Erro</c>: mensagem genérica com a correlação, sem detalhe de exceção.</summary>
[IgnoreAntiforgeryToken]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ErroModel : PageModel
{
    public string Correlacao { get; private set; } = string.Empty;

    public void OnGet() => Correlacao = Activity.Current?.TraceId.ToHexString() ?? HttpContext.TraceIdentifier;

    public void OnPost() => OnGet();
}
