using System.Data.Common;
using APICondominio.Saude;
using Microsoft.EntityFrameworkCore;

namespace APICondominio.Identidade;

/// <summary>
/// Base de usuários (T066). <c>GET /saude</c> só confere que o arquivo existe (T084); <c>/saude/detalhe</c> também abre a
/// base com uma consulta simples. Nunca cria o arquivo: base ausente = indisponível. As duas têm prazo (T133, T134).
/// </summary>
internal sealed class VerificacaoBaseUsuarios(AcessoBase acesso, VerificadorDados dados) : IVerificacaoSaudeAdicional
{
    public Task<bool> DisponivelSemGravacaoAsync(CancellationToken cancelamento) => dados.BaseExisteAsync(cancelamento);

    public async Task<bool> DisponivelAsync(CancellationToken cancelamento)
    {
        if (!await dados.BaseExisteAsync(cancelamento))
        {
            return false;
        }

        try
        {
            _ = await acesso.ExecutarAsync((contexto, parar) => contexto.Users.AsNoTracking().AnyAsync(parar), cancelamento);
            return true;
        }
        catch (Exception excecao) when (excecao is DbException or InvalidOperationException or BaseUsuariosIndisponivelException)
        {
            return false;
        }
    }
}
