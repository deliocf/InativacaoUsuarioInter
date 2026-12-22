using System.Globalization;
using APICondominio.Configuracao;
using APICondominio.Identidade;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace APICondominio.Pages;

/// <summary>
/// <c>/TrocarSenha</c>: troca obrigatória no primeiro acesso e troca voluntária. A troca gera um carimbo de segurança novo,
/// derrubando as outras sessões, e desliga <c>TrocaSenhaObrigatoria</c> (research R-03).
/// </summary>
public sealed class TrocarSenhaModel(UserManager<Usuario> usuarios, SignInManager<Usuario> entrada, IOptions<SenhaOptions> senha)
    : PageModel
{
    public const string MensagemConfirmacao = "A confirmação não confere com a nova senha.";

    public const string AvisoSucesso = "Senha alterada.";

    [BindProperty]
    public string? SenhaAtual { get; set; }

    [BindProperty]
    public string? NovaSenha { get; set; }

    [BindProperty]
    public string? Confirmacao { get; set; }

    public List<string> Erros { get; } = [];

    public bool TrocaObrigatoria => User.HasClaim(FabricaClaims.TrocaSenhaObrigatoria, "true");

    public string Regras => string.Format(
        CultureInfo.InvariantCulture,
        "A nova senha deve ter pelo menos {0} caracteres, com letra maiúscula, letra minúscula, dígito e símbolo, e ser diferente da senha inicial.",
        senha.Value.TamanhoMinimo);

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!string.Equals(NovaSenha, Confirmacao, StringComparison.Ordinal))
        {
            Erros.Add(MensagemConfirmacao);
            return Page();
        }

        var usuario = await usuarios.GetUserAsync(User);
        if (usuario is null)
        {
            return RedirectToPage("/Login");
        }

        // Senha e fim da troca obrigatória vão na mesma atualização (T122): uma queda ou conflito não deixa a senha nova com a
        // troca ainda pendente. Se a troca falhar, nada foi gravado e o valor em memória volta ao que era.
        var trocaPendente = usuario.TrocaSenhaObrigatoria;
        usuario.TrocaSenhaObrigatoria = false;
        var resultado = await usuarios.ChangePasswordAsync(usuario, SenhaAtual ?? string.Empty, NovaSenha ?? string.Empty);
        if (!resultado.Succeeded)
        {
            usuario.TrocaSenhaObrigatoria = trocaPendente;
            Erros.AddRange(resultado.Errors.Select(e => e.Description).Distinct(StringComparer.Ordinal));
            return Page();
        }

        await entrada.RefreshSignInAsync(usuario);
        TempData["Aviso"] = AvisoSucesso;
        return LocalRedirect(LoginModel.PaginaInicial);
    }
}
