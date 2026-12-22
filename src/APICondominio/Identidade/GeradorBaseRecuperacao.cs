using System.Diagnostics;
using System.Globalization;
using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Telemetria;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace APICondominio.Identidade;

/// <summary>
/// Comando <c>APICondominio.exe gerar-base-recuperacao --saida &lt;arquivo&gt;</c> (US6, FR-019, research R-13): gera uma base
/// nova com as migrações da versão instalada e só o <c>Admin</c> (senha inicial em hash, troca obrigatória e carimbo de
/// segurança novo), sem construir o servidor web nem abrir porta. Nunca sobrescreve um arquivo existente e nunca exibe a
/// senha. Código de saída 0 em sucesso e 1 em erro. Abre o span raiz <c>identidade.gerar_recuperacao</c>.
/// </summary>
internal static class GeradorBaseRecuperacao
{
    public const string Comando = "gerar-base-recuperacao";

    public static async Task<int> ExecutarAsync(
        string[] args, TextWriter saida, TextWriter erro, CancellationToken cancelamento = default,
        IConfiguration? configuracao = null, IPontoFalhaApi? pontoFalha = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(saida);
        ArgumentNullException.ThrowIfNull(erro);
        configuracao ??= LerConfiguracao();
        using var rastreamento = CriarRastreamento(configuracao);
        using var atividade = Instrumentacao.IniciarRaiz("identidade.gerar_recuperacao");

        var arquivo = LerSaida(args);
        if (arquivo is null)
        {
            Instrumentacao.Concluir(atividade, "definitiva", "SAIDA_AUSENTE");
            await erro.WriteLineAsync($"Uso: APICondominio.exe {Comando} --saida <arquivo>");
            return 1;
        }

        // Só os tempos interessam aqui: a cópia vai para --saida, e não para Armazenamento:DiretorioDados.
        var armazenamento = configuracao.GetSection(ArmazenamentoOptions.Secao).Get<ArmazenamentoOptions>() ?? new();
        var falhas = new List<string>();
        ValidadorArmazenamento.ValidarFaixas(armazenamento, falhas);
        if (falhas.Count > 0)
        {
            Instrumentacao.Concluir(atividade, "definitiva", "CONFIGURACAO_INVALIDA");
            await erro.WriteLineAsync(string.Join(Environment.NewLine, falhas));
            return 1;
        }

        var caminho = Path.GetFullPath(arquivo);
        var geracao = new Geracao(caminho, armazenamento, pontoFalha);
        try
        {
            if (!await geracao.ExecutarAsync(cancelamento))
            {
                Instrumentacao.Concluir(atividade, "definitiva", "SAIDA_EXISTENTE");
                await erro.WriteLineAsync($"O arquivo {caminho} já existe; nada foi alterado. Informe outro caminho em --saida.");
                return 1;
            }
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException or SqliteException
            or DbUpdateException or TimeoutException or InvalidOperationException)
        {
            // Mesma regra do seed: só o que pode passar sozinho é transitória (T131).
            var (resultado, status) = SeedUsuarioInicial.Classificar(excecao);
            Instrumentacao.Concluir(atividade, resultado, status);
            await erro.WriteLineAsync($"Não foi possível gerar a base de recuperação ({excecao.GetType().Name}: {excecao.Message}).");
            return 1;
        }

        Instrumentacao.Concluir(atividade, "sucesso", "GERADA");
        await saida.WriteLineAsync(
            $"Base de recuperação gerada em {caminho}: usuário {SeedUsuarioInicial.NomeAdmin} com a senha inicial e troca obrigatória no primeiro acesso.");
        await saida.WriteLineAsync("Guarde o arquivo em local restrito à equipe autorizada. Procedimento: docs/apicondominio/recuperacao.md.");
        return 0;
    }

    private static string? LerSaida(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--saida", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    /// <summary>Exporta o span por OTLP quando <c>Telemetria:OtlpEndpoint</c> está configurado (mesmas fontes da aplicação).</summary>
    private static TracerProvider? CriarRastreamento(IConfiguration configuracao)
    {
        var endpoint = configuracao[$"{TelemetriaOptions.Secao}:{nameof(TelemetriaOptions.OtlpEndpoint)}"];
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            ? Sdk.CreateTracerProviderBuilder().AddSource(Instrumentacao.Nome).AddOtlpExporter(o => o.Endpoint = uri).Build()
            : null;
    }

    /// <summary>As mesmas fontes da aplicação: padrões publicados, arquivo externo e variáveis de ambiente.</summary>
    private static IConfigurationRoot LerConfiguracao() => new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: true)
        .AdicionarFontesApiCondominio()
        .Build();

    /// <summary>
    /// Todo o acesso a <c>--saida</c> num só trabalho, com o prazo <c>Armazenamento:TimeoutMigracaoSegundos</c> (T135): o local
    /// pode ser um compartilhamento parado, que prende até a consulta de existência. Só apaga o arquivo que ele mesmo criou.
    /// </summary>
    private sealed class Geracao(string caminho, ArmazenamentoOptions armazenamento, IPontoFalhaApi? pontoFalha)
    {
        private const int Consultando = 0;
        private const int Criando = 1;
        private const int Abandonada = 2;

        private readonly TaskCompletionSource _encerrada = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _estado = Consultando;

        /// <summary>Gera a base; <c>false</c> se o arquivo já existia (nada é alterado).</summary>
        public async Task<bool> ExecutarAsync(CancellationToken cancelamento)
        {
            var prazo = TimeSpan.FromSeconds(armazenamento.TimeoutMigracaoSegundos);
            try
            {
                return await SeedUsuarioInicial.ComPrazoAsync(GerarAsync, prazo, cancelamento);
            }
            catch (TimeoutException excecao)
            {
                var mensagem = string.Create(
                    CultureInfo.InvariantCulture,
                    $"o local de --saida não respondeu ou foi lento demais para o prazo de {armazenamento.TimeoutMigracaoSegundos} s (Armazenamento:TimeoutMigracaoSegundos)");
                if (Interlocked.CompareExchange(ref _estado, Abandonada, Consultando) == Consultando)
                {
                    throw new TimeoutException(mensagem + "; nada foi criado", excecao);
                }

                // O trabalho já criou o arquivo: espera, com um prazo igual, que ele mesmo pare e o apague.
                var apagado = await Task.WhenAny(_encerrada.Task, Task.Delay(prazo, cancelamento)) == _encerrada.Task;
                throw new TimeoutException(
                    apagado ? mensagem : $"{mensagem}; apague o arquivo incompleto {caminho} quando o local voltar", excecao);
            }
        }

        private async Task<bool> GerarAsync(CancellationToken parar)
        {
            pontoFalha?.Atingido(PontoFalhaApi.SaidaRecuperacao);
            if (File.Exists(caminho))
            {
                return false;
            }

            parar.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(caminho) ?? caminho);

            // A partir daqui o arquivo é deste comando; um trabalho já abandonado não chega a criá-lo.
            if (Interlocked.CompareExchange(ref _estado, Criando, Consultando) != Consultando)
            {
                throw new OperationCanceledException(parar);
            }

            try
            {
                await CriarBaseAsync(parar);
                return true;
            }
            catch
            {
                SqliteConnection.ClearAllPools();
                TentarApagar(caminho);
                throw;
            }
            finally
            {
                _encerrada.TrySetResult();
            }
        }

        /// <summary>
        /// Cria a base com as migrações e o mesmo seed da partida. O arquivo é novo e só deste comando: não há trava de migração
        /// a disputar.
        /// </summary>
        private async Task CriarBaseAsync(CancellationToken parar)
        {
            var servicos = new ServiceCollection();
            servicos.AddLogging();
            servicos.AddDbContext<ContextoIdentidade>(o => ContextoIdentidade.Configurar(o, caminho, armazenamento.SqliteBusyTimeoutMs));
            servicos.AddIdentityCore<Usuario>().AddEntityFrameworkStores<ContextoIdentidade>();
            await using (var provedor = servicos.BuildServiceProvider())
            await using (var escopo = provedor.CreateAsyncScope())
            {
                await SeedUsuarioInicial.GarantirAsync(escopo.ServiceProvider, parar);
            }

            SqliteConnection.ClearAllPools();
        }
    }

    private static void TentarApagar(string caminho)
    {
        try
        {
            File.Delete(caminho);
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine(excecao.Message);
        }
    }
}
