using APICondominio.Identidade;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace APICondominio.Pages;

/// <summary><c>/Sair</c>: só o POST (com antiforgery) encerra a sessão; o GET mostra o botão.</summary>
public sealed class SairModel(SignInManager<Usuario> entrada) : PageModel
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await entrada.SignOutAsync();
        return RedirectToPage("/Login");
    }
}
