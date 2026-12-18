using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace APICondominio.Identidade;

/// <summary>Emite a claim <c>troca_senha_obrigatoria=true</c> enquanto o usuário não trocar a senha inicial (R-03).</summary>
internal sealed class FabricaClaims(
    UserManager<Usuario> usuarios, RoleManager<IdentityRole> papeis, IOptions<IdentityOptions> opcoes)
    : UserClaimsPrincipalFactory<Usuario, IdentityRole>(usuarios, papeis, opcoes)
{
    public const string TrocaSenhaObrigatoria = "troca_senha_obrigatoria";

    protected override async Task<ClaimsIdentity> GenerateClaimsAsync(Usuario user)
    {
        var identidade = await base.GenerateClaimsAsync(user);
        if (user.TrocaSenhaObrigatoria)
        {
            identidade.AddClaim(new Claim(TrocaSenhaObrigatoria, "true"));
        }

        return identidade;
    }
}
