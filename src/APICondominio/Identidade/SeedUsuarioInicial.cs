using System.Globalization;
using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Telemetria;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace APICondominio.Identidade;

/// <summary>
/// Migrações e usuário inicial (FR-017, data-model §1.1, research R-03), na partida e antes de o servidor aceitar
/// requisições: aplica as migrações (falha impede a partida) e, se não houver <c>ADMIN</c>, cria <c>Admin</c> com a senha
/// inicial do SDD (RF-04) e troca obrigatória. Nunca altera um usuário existente; a corrida entre duas partidas é
/// resolvida pela <see cref="TravaMigracao"/> e, no usuário, pelo índice único de <c>NormalizedUserName</c>. Tudo tem o
/// prazo <c>Armazenamento:TimeoutMigracaoSegundos</c>; esgotado, a partida falha com a causa (T127). Abre o span raiz <c>identidade.seed</c>, com
/// <c>resultado</c> nos valores da constituição e <c>criado</c>/<c>existente</c> em <c>status_detalhado</c> (T125).
/// </summary>
internal sealed partial class SeedUsuarioInicial(
    IServiceScopeFactory escopos,
    IOptions<ArmazenamentoOptions> armazenamento,
    IPontoFalhaApi pontoFalha,
    ILogger<SeedUsuarioInicial> logger) : IEtapaPartida
{
    /// <summary>Nome do usuário inicial.</summary>
    public const string NomeAdmin = "Admin";

    /// <summary>Senha inicial definida pelo SDD (RF-04); só vale até a troca obrigatória no primeiro acesso.</summary>
    internal const string SenhaInicial = "Inter@2027";

    public async Task ExecutarAsync(CancellationToken cancelamento)
    {
        using var atividade = Instrumentacao.IniciarRaiz("identidade.seed");
        try
        {
            var situacao = await PrepararAsync(cancelamento);
            Instrumentacao.Concluir(atividade, "sucesso", situacao);
            LogSeed(logger, situacao);
        }
        catch (Exception excecao)
        {
            // A falha segue e impede a partida; o span termina classificado, sem a mensagem (pode trazer o caminho da base).
            var (resultado, status) = Classificar(excecao);
            Instrumentacao.Concluir(atividade, resultado, status);
            throw;
        }
    }

    /// <summary>
    /// Executa <paramref name="trabalho"/> fora do chamador e o aguarda só até <paramref name="prazo"/>: o SQLite é síncrono
    /// e, num disco parado, não observa o cancelamento. O trabalho recebe o cancelamento do prazo e, se for abandonado, para
    /// no próximo passo e libera os próprios recursos. Prazo esgotado = <see cref="TimeoutException"/>.
    /// </summary>
    internal static async Task<T> ComPrazoAsync<T>(
        Func<CancellationToken, Task<T>> trabalho, TimeSpan prazo, CancellationToken cancelamento)
    {
        var fonte = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
        fonte.CancelAfter(prazo);
        var execucao = Task.Run(
            async () =>
            {
                using (fonte)
                {
                    return await trabalho(fonte.Token);
                }
            },
            CancellationToken.None);
        try
        {
            return await execucao.WaitAsync(prazo, cancelamento);
        }
        catch (OperationCanceledException excecao) when (!cancelamento.IsCancellationRequested)
        {
            throw new TimeoutException(excecao.Message, excecao);
        }
    }

    /// <summary>Migra e cria o usuário inicial com a trava desta partida, dentro do prazo.</summary>
    private async Task<string> PrepararAsync(CancellationToken cancelamento)
    {
        var caminhoBase = armazenamento.Value.CaminhoBase;
        var segundos = armazenamento.Value.TimeoutMigracaoSegundos;
        var comTrava = false;
        try
        {
            return await ComPrazoAsync(
                async parar =>
                {
                    await using var escopo = escopos.CreateAsyncScope();
                    var contexto = escopo.ServiceProvider.GetRequiredService<ContextoIdentidade>();
                    await using var trava = await TravaMigracao.ObterAsync(caminhoBase, parar);
                    Volatile.Write(ref comTrava, true);
                    if (await TravaMigracao.RemoverOrfaAsync(contexto, caminhoBase, parar))
                    {
                        LogTravaOrfa(logger);
                    }

                    pontoFalha.Atingido(PontoFalhaApi.MigracaoBase);
                    return await GarantirAsync(escopo.ServiceProvider, parar);
                },
                TimeSpan.FromSeconds(segundos),
                cancelamento);
        }
        catch (TimeoutException excecao)
        {
            var causa = Volatile.Read(ref comTrava)
                ? "o disco não respondeu ou a migração é longa demais para o prazo"
                : "outra partida da aplicação ainda está preparando a mesma base";
            throw new TimeoutException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A base de usuários não ficou pronta em {segundos} s (Armazenamento:TimeoutMigracaoSegundos): {causa}."),
                excecao);
        }
    }

    /// <summary>
    /// Classe da falha (Princípios II e IV): base ocupada, erro de E/S, prazo e cancelamento podem passar numa nova partida
    /// (<c>transitoria</c>); base corrompida, sem permissão ou incompatível exige correção (<c>definitiva</c>).
    /// </summary>
    internal static (string Resultado, string Status) Classificar(Exception excecao)
    {
        for (var atual = excecao; atual is not null; atual = atual.InnerException)
        {
            switch (atual)
            {
                case SqliteException sqlite:
                    // SQLITE_BUSY (5), SQLITE_LOCKED (6) e SQLITE_IOERR (10).
                    return (sqlite.SqliteErrorCode is 5 or 6 or 10 ? "transitoria" : "definitiva",
                        string.Create(CultureInfo.InvariantCulture, $"SQLITE_{sqlite.SqliteErrorCode}"));
                case IOException or TimeoutException or OperationCanceledException:
                    return ("transitoria", atual.GetType().Name);
            }
        }

        return ("definitiva", excecao.GetType().Name);
    }

    /// <summary>Aplica as migrações e cria o <c>Admin</c> se ausente. Retorna <c>criado</c> ou <c>existente</c>.</summary>
    internal static async Task<string> GarantirAsync(IServiceProvider servicos, CancellationToken cancelamento)
    {
        var contexto = servicos.GetRequiredService<ContextoIdentidade>();
        await contexto.Database.MigrateAsync(cancelamento);
        await contexto.UsarJournalDeleteAsync(cancelamento);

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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trava de migração deixada por uma partida interrompida foi removida.")]
    private static partial void LogTravaOrfa(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Base de usuários pronta; usuário inicial {Resultado}.")]
    private static partial void LogSeed(ILogger logger, string resultado);
}
