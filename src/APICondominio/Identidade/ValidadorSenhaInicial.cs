using Microsoft.AspNetCore.Identity;

namespace APICondominio.Identidade;

/// <summary>Recusa a senha inicial do SDD como nova senha (research R-03).</summary>
internal sealed class ValidadorSenhaInicial : IPasswordValidator<Usuario>
{
    public const string Codigo = "SenhaInicial";

    public const string Mensagem = "A nova senha não pode ser a senha inicial.";

    public Task<IdentityResult> ValidateAsync(UserManager<Usuario> manager, Usuario user, string? password) =>
        Task.FromResult(string.Equals(password, SeedUsuarioInicial.SenhaInicial, StringComparison.Ordinal)
            ? IdentityResult.Failed(new IdentityError { Code = Codigo, Description = Mensagem })
            : IdentityResult.Success);
}
