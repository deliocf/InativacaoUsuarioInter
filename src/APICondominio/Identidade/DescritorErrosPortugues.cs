using System.Globalization;
using Microsoft.AspNetCore.Identity;

namespace APICondominio.Identidade;

/// <summary>Mensagens do Identity exibidas na interface, em português (contracts/interface-web.md).</summary>
internal sealed class DescritorErrosPortugues : IdentityErrorDescriber
{
    public override IdentityError PasswordTooShort(int length) => Erro(
        nameof(PasswordTooShort), string.Format(CultureInfo.InvariantCulture, "A senha deve ter pelo menos {0} caracteres.", length));

    public override IdentityError PasswordRequiresUpper() => Erro(nameof(PasswordRequiresUpper), "A senha deve ter ao menos uma letra maiúscula.");

    public override IdentityError PasswordRequiresLower() => Erro(nameof(PasswordRequiresLower), "A senha deve ter ao menos uma letra minúscula.");

    public override IdentityError PasswordRequiresDigit() => Erro(nameof(PasswordRequiresDigit), "A senha deve ter ao menos um dígito.");

    public override IdentityError PasswordRequiresNonAlphanumeric() =>
        Erro(nameof(PasswordRequiresNonAlphanumeric), "A senha deve ter ao menos um símbolo.");

    public override IdentityError PasswordMismatch() => Erro(nameof(PasswordMismatch), "Senha atual incorreta.");

    public override IdentityError DefaultError() => Erro(nameof(DefaultError), "Não foi possível concluir a operação.");

    private static IdentityError Erro(string codigo, string descricao) => new() { Code = codigo, Description = descricao };
}
