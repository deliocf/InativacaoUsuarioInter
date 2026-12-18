using System.Data.Common;
using APICondominio.Configuracao;
using APICondominio.Saude;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace APICondominio.Identidade;

/// <summary>
/// <c>GET /saude</c> e <c>/saude/detalhe</c> (T066): a base de usuários existe e abre (consulta simples). Nunca cria o
/// arquivo: base ausente = indisponível.
/// </summary>
internal sealed class VerificacaoBaseUsuarios(ContextoIdentidade contexto, IOptions<ArmazenamentoOptions> armazenamento)
    : IVerificacaoSaudeAdicional
{
    public async Task<bool> DisponivelAsync(CancellationToken cancelamento)
    {
        if (!File.Exists(armazenamento.Value.CaminhoBase))
        {
            return false;
        }

        try
        {
            _ = await contexto.Users.AsNoTracking().AnyAsync(cancelamento);
            return true;
        }
        catch (DbException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }
}
