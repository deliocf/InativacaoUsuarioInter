using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.Options;

namespace APICondominio.Identidade;

/// <summary>
/// Autenticação padrão, exceto durante o tratamento de um erro: se a conferência da sessão também falhar ali, a página
/// <c>/Erro</c>, que é anônima, segue sem usuário. Sem isso, com a base de usuários bloqueada, a falha original se repetiria
/// ao montar a própria página de erro, e o usuário receberia um 500 vazio, sem a correlação (T128). Não dá acesso a nada: as
/// páginas protegidas continuam exigindo um usuário autenticado.
/// </summary>
internal sealed class AutenticacaoNaPaginaErro(
    IAuthenticationSchemeProvider esquemas,
    IAuthenticationHandlerProvider tratadores,
    IClaimsTransformation transformacao,
    IOptions<AuthenticationOptions> opcoes) : AuthenticationService(esquemas, tratadores, transformacao, opcoes)
{
    public override async Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
    {
        try
        {
            return await base.AuthenticateAsync(context, scheme);
        }
        catch (Exception) when (context.Features.Get<IExceptionHandlerFeature>() is not null)
        {
            return AuthenticateResult.NoResult();
        }
    }
}
