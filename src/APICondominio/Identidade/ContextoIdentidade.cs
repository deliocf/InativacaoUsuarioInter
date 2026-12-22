using System.Data.Common;
using System.Globalization;
using APICondominio.Recebimento;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace APICondominio.Identidade;

/// <summary>
/// Base de usuários <c>&lt;DiretorioDados&gt;\database.db</c> (SQLite, migrações EF; data-model §1, research R-03).
/// O índice único em <c>NormalizedUserName</c> (<c>UserNameIndex</c>, do Identity) torna o seed idempotente.
/// </summary>
public sealed class ContextoIdentidade(DbContextOptions<ContextoIdentidade> opcoes) : IdentityDbContext<Usuario>(opcoes)
{
    /// <summary>
    /// Cadeia de conexão da base: sem pool, para que parar o host libere o arquivo (restauração, R-13), e com o tempo de
    /// comando explícito. É ele que limita a espera por uma base bloqueada: o provedor repete o comando por conta própria até
    /// esse tempo, que por padrão é 30 s (T128).
    /// </summary>
    public static string CadeiaConexao(string caminhoBase, int busyTimeoutMs) => new SqliteConnectionStringBuilder
    {
        DataSource = caminhoBase,
        Pooling = false,

        DefaultTimeout = PrazoSegundos(busyTimeoutMs),
    }.ToString();

    /// <summary>
    /// Prazo de um acesso à base. O provedor só aceita segundos inteiros, e 0 significa sem limite: arredonda para cima.
    /// </summary>
    public static int PrazoSegundos(int busyTimeoutMs) => (busyTimeoutMs + 999) / 1000;

    /// <summary>Opções do contexto sobre <paramref name="caminhoBase"/>, com o <c>busy_timeout</c> aplicado a cada abertura.</summary>
    public static void Configurar(DbContextOptionsBuilder opcoes, string caminhoBase, int busyTimeoutMs, IPontoFalhaApi? pontoFalha = null) =>
        opcoes.UseSqlite(CadeiaConexao(caminhoBase, busyTimeoutMs)).AddInterceptors(new PragmasSqlite(busyTimeoutMs, pontoFalha));

    /// <summary>
    /// <c>PRAGMA journal_mode=DELETE</c> (sem <c>-wal</c>/<c>-shm</c> persistentes: restaurar é trocar um arquivo). O modo
    /// fica gravado na base, e o EF Core a cria em WAL; por isso basta aplicá-lo depois das migrações. A cada conexão, ele
    /// acrescentaria uma segunda espera quando a base está bloqueada (T128).
    /// </summary>
    public Task UsarJournalDeleteAsync(CancellationToken cancelamento) =>
        Database.ExecuteSqlRawAsync("PRAGMA journal_mode=DELETE;", cancelamento);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<Usuario>(u =>
        {
            u.Property(x => x.TrocaSenhaObrigatoria).IsRequired();
            u.HasIndex(x => x.NormalizedUserName).HasDatabaseName("UserNameIndex").IsUnique();
        });
    }
}

/// <summary>
/// Executa <c>PRAGMA busy_timeout</c> a cada conexão aberta (data-model §1.2), sem precisar de acesso à base. O valor é um
/// décimo do configurado: o SQLite espera em passos curtos dentro de cada tentativa, e o tempo de comando encerra a soma
/// delas. Com o valor inteiro, uma única tentativa passaria do prazo (no Windows ela dura cerca de 1,5 vez o pedido).
/// </summary>
internal sealed class PragmasSqlite(int busyTimeoutMs, IPontoFalhaApi? pontoFalha) : DbConnectionInterceptor
{
    private string Comando => string.Create(
        CultureInfo.InvariantCulture, $"PRAGMA busy_timeout={busyTimeoutMs / 10};");

    public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        pontoFalha?.Atingido(PontoFalhaApi.AberturaBase);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        pontoFalha?.Atingido(PontoFalhaApi.AberturaBase);
        return ValueTask.FromResult(result);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var comando = connection.CreateCommand();
        comando.CommandText = Comando;
        comando.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var comando = connection.CreateCommand();
        comando.CommandText = Comando;
        await comando.ExecuteNonQueryAsync(cancellationToken);
    }
}

/// <summary>Usado só por <c>dotnet ef migrations</c> (tempo de design), sobre uma base temporária.</summary>
internal sealed class FabricaContextoDesign : IDesignTimeDbContextFactory<ContextoIdentidade>
{
    public ContextoIdentidade CreateDbContext(string[] args)
    {
        var opcoes = new DbContextOptionsBuilder<ContextoIdentidade>();
        ContextoIdentidade.Configurar(opcoes, Path.Combine(Path.GetTempPath(), "apicondominio-design.db"), 5000);
        return new ContextoIdentidade(opcoes.Options);
    }
}
