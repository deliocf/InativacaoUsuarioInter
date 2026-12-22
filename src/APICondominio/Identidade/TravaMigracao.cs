using Microsoft.EntityFrameworkCore;

namespace APICondominio.Identidade;

/// <summary>
/// Exclusão entre partidas que migram a mesma base (T127, Princípio III). O EF Core grava uma linha em
/// <c>__EFMigrationsLock</c> e, se o processo morre antes de apagá-la, toda partida seguinte espera por ela sem fim. Aqui
/// quem decide é um arquivo aberto sem compartilhamento, <c>database.db.migracao</c>, que o sistema operacional libera
/// quando o processo termina, mesmo numa queda. Com ele em mãos, nenhuma outra partida está migrando; logo, uma linha que
/// exista na tabela é órfã e pode ser apagada.
/// </summary>
internal static class TravaMigracao
{
    /// <summary>Sufixo do arquivo de trava, ao lado da base. Ele fica vazio e não é apagado: só a abertura importa.</summary>
    public const string Sufixo = ".migracao";

    private static readonly TimeSpan IntervaloTentativa = TimeSpan.FromMilliseconds(100);

    /// <summary>Espera a vez desta partida, até o cancelamento. Descartar o retorno libera a trava.</summary>
    public static async Task<FileStream> ObterAsync(string caminhoBase, CancellationToken cancelamento)
    {
        while (true)
        {
            cancelamento.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(caminhoBase + Sufixo, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException excecao) when (EmUso(excecao))
            {
                await Task.Delay(IntervaloTentativa, cancelamento);
            }
        }
    }

    /// <summary>Apaga a linha órfã do EF Core. Só pode ser chamado com a trava em mãos. Retorna se havia uma.</summary>
    public static async Task<bool> RemoverOrfaAsync(ContextoIdentidade contexto, string caminhoBase, CancellationToken cancelamento)
    {
        if (!File.Exists(caminhoBase))
        {
            return false;
        }

        var tabelas = await contexto.Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS \"Value\" FROM sqlite_master WHERE type = 'table' AND name = '__EFMigrationsLock'")
            .ToListAsync(cancelamento);
        return tabelas is [> 0] && await contexto.Database.ExecuteSqlRawAsync("DELETE FROM \"__EFMigrationsLock\"", cancelamento) > 0;
    }

    /// <summary>Aberto por outro processo: violação de compartilhamento ou de bloqueio (Windows: 32 e 33).</summary>
    private static bool EmUso(IOException excecao) =>
        excecao.GetType() == typeof(IOException) && (!OperatingSystem.IsWindows() || (excecao.HResult & 0xFFFF) is 32 or 33);
}
