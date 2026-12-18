using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace APICondominio.Identidade;

/// <summary>
/// Filtro global de páginas (CA-11): com a claim <c>troca_senha_obrigatoria</c>, toda página redireciona a
/// <c>/TrocarSenha</c>, exceto ela mesma, <c>/Sair</c> e <c>/Erro</c>. Roda depois da autorização, antes do handler: um POST
/// (ex.: upload) com troca pendente não tem efeito.
/// </summary>
internal sealed class FiltroTrocaSenhaObrigatoria : IAsyncPageFilter
{
    private static readonly string[] Liberadas = ["/TrocarSenha", "/Sair", "/Erro"];

    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var pagina = context.ActionDescriptor.ViewEnginePath;
        if (context.HttpContext.User.HasClaim(FabricaClaims.TrocaSenhaObrigatoria, "true")
            && !Liberadas.Contains(pagina, StringComparer.OrdinalIgnoreCase))
        {
            context.Result = new RedirectToPageResult("/TrocarSenha");
            return;
        }

        await next();
    }
}
