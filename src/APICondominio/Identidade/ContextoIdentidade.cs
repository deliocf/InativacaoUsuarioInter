using System.Data.Common;
using System.Globalization;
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
    /// <summary>Cadeia de conexão da base: sem pool, para que parar o host libere o arquivo (restauração, R-13).</summary>
    public static string CadeiaConexao(string caminhoBase) => new SqliteConnectionStringBuilder
    {
        DataSource = caminhoBase,
        Pooling = false,
    }.ToString();

    /// <summary>Opções do contexto sobre <paramref name="caminhoBase"/>, com os PRAGMAs aplicados a cada abertura.</summary>
    public static void Configurar(DbContextOptionsBuilder opcoes, string caminhoBase, int busyTimeoutMs) =>
        opcoes.UseSqlite(CadeiaConexao(caminhoBase)).AddInterceptors(new PragmasSqlite(busyTimeoutMs));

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
/// Executa <c>PRAGMA journal_mode=DELETE</c> (sem <c>-wal</c>/<c>-shm</c> persistentes: restaurar é trocar um arquivo) e
/// <c>PRAGMA busy_timeout</c> a cada conexão aberta (data-model §1.2).
/// </summary>
internal sealed class PragmasSqlite(int busyTimeoutMs) : DbConnectionInterceptor
{
    private string Comando => string.Create(
        CultureInfo.InvariantCulture, $"PRAGMA journal_mode=DELETE; PRAGMA busy_timeout={busyTimeoutMs};");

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
