using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;

namespace APICondominio.Identidade;

/// <summary>
/// Repositório do Identity em que cada operação que toca a base passa por <see cref="AcessoBase"/> (T134): tem prazo, ocupa uma
/// vaga e usa um contexto só dela, nunca o da requisição. Senha, carimbo de segurança e fim da troca obrigatória vão num único
/// <c>UPDATE</c>: um acesso abandonado grava tudo ou nada.
/// <para>Estas são as operações que a interface usa; uma operação nova do Identity precisa entrar aqui.</para>
/// </summary>
internal sealed class RepositorioUsuarios(ContextoIdentidade contexto, AcessoBase acesso, IdentityErrorDescriber? descritor = null)
    : UserStore<Usuario, IdentityRole, ContextoIdentidade>(contexto, descritor)
{
    public override Task<Usuario?> FindByIdAsync(string userId, CancellationToken cancellationToken = default) =>
        ExecutarAsync((usuarios, parar) => usuarios.FindByIdAsync(userId, parar), cancellationToken);

    public override Task<Usuario?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken = default) =>
        ExecutarAsync((usuarios, parar) => usuarios.FindByNameAsync(normalizedUserName, parar), cancellationToken);

    public override Task<IdentityResult> CreateAsync(Usuario user, CancellationToken cancellationToken = default) =>
        ExecutarAsync((usuarios, parar) => usuarios.CreateAsync(user, parar), cancellationToken);

    public override Task<IdentityResult> UpdateAsync(Usuario user, CancellationToken cancellationToken = default) =>
        ExecutarAsync((usuarios, parar) => usuarios.UpdateAsync(user, parar), cancellationToken);

    public override Task<IdentityResult> DeleteAsync(Usuario user, CancellationToken cancellationToken = default) =>
        ExecutarAsync((usuarios, parar) => usuarios.DeleteAsync(user, parar), cancellationToken);

    public override Task<IList<Claim>> GetClaimsAsync(Usuario user, CancellationToken cancellationToken = default) =>
        ExecutarAsync((usuarios, parar) => usuarios.GetClaimsAsync(user, parar), cancellationToken);

    public override Task<IList<string>> GetRolesAsync(Usuario user, CancellationToken cancellationToken = default) =>
        ExecutarAsync((usuarios, parar) => usuarios.GetRolesAsync(user, parar), cancellationToken);

    private Task<T> ExecutarAsync<T>(
        Func<UserStore<Usuario, IdentityRole, ContextoIdentidade>, CancellationToken, Task<T>> operacao, CancellationToken cancelamento) =>
        acesso.ExecutarAsync(
            async (contextoProprio, parar) =>
            {
                using var usuarios = new UserStore<Usuario, IdentityRole, ContextoIdentidade>(contextoProprio, ErrorDescriber);
                return await operacao(usuarios, parar);
            },
            cancelamento);
}
