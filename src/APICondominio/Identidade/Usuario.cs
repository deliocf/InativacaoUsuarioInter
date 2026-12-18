using Microsoft.AspNetCore.Identity;

namespace APICondominio.Identidade;

/// <summary>Usuário da interface web (data-model §1.1): o esquema do Identity com a coluna <c>TrocaSenhaObrigatoria</c>.</summary>
public sealed class Usuario : IdentityUser
{
    /// <summary><c>true</c> no seed e na cópia de recuperação; <c>false</c> depois de uma troca de senha bem-sucedida.</summary>
    public bool TrocaSenhaObrigatoria { get; set; }
}
