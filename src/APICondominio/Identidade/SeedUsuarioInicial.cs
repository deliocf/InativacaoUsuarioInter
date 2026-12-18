using System.Diagnostics;
using APICondominio.Telemetria;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace APICondominio.Identidade;

/// <summary>
/// Migrações e usuário inicial (FR-017, data-model §1.1, research R-03), na partida e antes de o servidor aceitar
/// requisições: aplica as migrações (falha impede a partida) e, se não houver <c>ADMIN</c>, cria <c>Admin</c> com a senha
/// inicial do SDD (RF-04) e troca obrigatória. Nunca altera um usuário existente; a corrida entre duas partidas é
/// resolvida pelo índice único de <c>NormalizedUserName</c>. Abre o span raiz <c>identidade.seed</c>.
/// </summary>
internal sealed partial class SeedUsuarioInicial(IServiceScopeFactory escopos, ILogger<SeedUsuarioInicial> logger) : IEtapaPartida
{
    /// <summary>Nome do usuário inicial.</summary>
    public const string NomeAdmin = "Admin";

    /// <summary>Senha inicial definida pelo SDD (RF-04); só vale até a troca obrigatória no primeiro acesso.</summary>
    internal const string SenhaInicial = "Inter@2027";

    public async Task ExecutarAsync(CancellationToken cancelamento)
    {
        using var atividade = Instrumentacao.IniciarRaiz("identidade.seed");
        await using var escopo = escopos.CreateAsyncScope();
        var resultado = await GarantirAsync(escopo.ServiceProvider, cancelamento);
        atividade?.SetTag(Instrumentacao.Atributos.Resultado, resultado);
        LogSeed(logger, resultado);
    }

    /// <summary>Aplica as migrações e cria o <c>Admin</c> se ausente. Retorna <c>criado</c> ou <c>existente</c>.</summary>
    internal static async Task<string> GarantirAsync(IServiceProvider servicos, CancellationToken cancelamento)
    {
        var contexto = servicos.GetRequiredService<ContextoIdentidade>();
        await contexto.Database.MigrateAsync(cancelamento);

        var usuarios = servicos.GetRequiredService<UserManager<Usuario>>();
        if (await usuarios.FindByNameAsync(NomeAdmin) is not null)
        {
            return "existente";
        }

        // Sem passar a senha a CreateAsync: os validadores recusariam a própria senha inicial (ValidadorSenhaInicial).
        var admin = new Usuario { UserName = NomeAdmin, TrocaSenhaObrigatoria = true, LockoutEnabled = true };
        admin.PasswordHash = usuarios.PasswordHasher.HashPassword(admin, SenhaInicial);
        try
        {
            var criacao = await usuarios.CreateAsync(admin);
            if (criacao.Succeeded)
            {
                return "criado";
            }

            if (criacao.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName)))
            {
                return "existente";
            }

            throw new InvalidOperationException(
                "Não foi possível criar o usuário inicial: " + string.Join("; ", criacao.Errors.Select(e => e.Code)));
        }
        catch (DbUpdateException excecao) when (excecao.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            // Partida concorrente criou o Admin entre a consulta e a inserção (violação do índice único).
            return "existente";
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Base de usuários pronta; usuário inicial {Resultado}.")]
    private static partial void LogSeed(ILogger logger, string resultado);
}
