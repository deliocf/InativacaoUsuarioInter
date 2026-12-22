using APICondominio.Identidade;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace APICondominio.Pages;

/// <summary>
/// <c>/Login</c> (contracts/interface-web.md): a mesma mensagem para usuário inexistente, senha errada e conta bloqueada;
/// 5 falhas bloqueiam por 15 min. Sem cadastro nem recuperação: a orientação é procurar a Rocket-Tec.
/// </summary>
public sealed class LoginModel(SignInManager<Usuario> entrada, UserManager<Usuario> usuarios) : PageModel
{
    public const string MensagemFalha = "Usuário ou senha inválidos.";

    /// <summary>Página inicial relativa à aplicação, que pode estar num diretório virtual do IIS (T126).</summary>
    internal const string PaginaInicial = "~/";

    [BindProperty]
    public string? Usuario { get; set; }

    [BindProperty]
    public string? Senha { get; set; }

    public string? Erro { get; private set; }

    public IActionResult OnGet() => User.Identity?.IsAuthenticated == true ? LocalRedirect(PaginaInicial) : Page();

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        if (string.IsNullOrWhiteSpace(Usuario) || string.IsNullOrEmpty(Senha))
        {
            Erro = MensagemFalha;
            return Page();
        }

        var resultado = await entrada.PasswordSignInAsync(Usuario.Trim(), Senha, isPersistent: false, lockoutOnFailure: true);
        Senha = null;
        if (!resultado.Succeeded)
        {
            Erro = MensagemFalha;
            return Page();
        }

        var usuario = await usuarios.FindByNameAsync(Usuario.Trim());
        if (usuario?.TrocaSenhaObrigatoria == true)
        {
            return RedirectToPage("/TrocarSenha");
        }

        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : PaginaInicial);
    }
}
