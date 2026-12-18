using System.Diagnostics;
using APICondominio.Configuracao;
using APICondominio.Telemetria;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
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

    public static async Task<int> ExecutarAsync(string[] args, TextWriter saida, TextWriter erro, CancellationToken cancelamento = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(saida);
        ArgumentNullException.ThrowIfNull(erro);
        using var rastreamento = CriarRastreamento();
        using var atividade = Instrumentacao.IniciarRaiz("identidade.gerar_recuperacao");

        var arquivo = LerSaida(args);
        if (arquivo is null)
        {
            atividade?.SetTag(Instrumentacao.Atributos.Resultado, "definitiva");
            await erro.WriteLineAsync($"Uso: APICondominio.exe {Comando} --saida <arquivo>");
            return 1;
        }

        var caminho = Path.GetFullPath(arquivo);
        if (File.Exists(caminho))
        {
            atividade?.SetTag(Instrumentacao.Atributos.Resultado, "definitiva");
            await erro.WriteLineAsync($"O arquivo {caminho} já existe; nada foi alterado. Informe outro caminho em --saida.");
            return 1;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            await GerarAsync(caminho, cancelamento);
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException)
        {
            atividade?.SetTag(Instrumentacao.Atributos.Resultado, "transitoria");
            await erro.WriteLineAsync($"Não foi possível gerar a base de recuperação ({excecao.GetType().Name}: {excecao.Message}).");
            SqliteConnection.ClearAllPools();
            TentarApagar(caminho);
            return 1;
        }

        atividade?.SetTag(Instrumentacao.Atributos.Resultado, "sucesso");
        await saida.WriteLineAsync(
            $"Base de recuperação gerada em {caminho}: usuário {SeedUsuarioInicial.NomeAdmin} com a senha inicial e troca obrigatória no primeiro acesso.");
        await saida.WriteLineAsync("Guarde o arquivo em local restrito à equipe autorizada. Procedimento: docs/apicondominio/recuperacao.md.");
        return 0;
    }

    /// <summary>Cria a base em <paramref name="caminho"/> com as migrações e o mesmo seed da partida.</summary>
    internal static async Task GerarAsync(string caminho, CancellationToken cancelamento)
    {
        var servicos = new ServiceCollection();
        servicos.AddLogging();
        servicos.AddDbContext<ContextoIdentidade>(o => ContextoIdentidade.Configurar(o, caminho, 5000));
        servicos.AddIdentityCore<Usuario>().AddEntityFrameworkStores<ContextoIdentidade>();
        await using (var provedor = servicos.BuildServiceProvider())
        {
            await using var escopo = provedor.CreateAsyncScope();
            await SeedUsuarioInicial.GarantirAsync(escopo.ServiceProvider, cancelamento);
        }

        SqliteConnection.ClearAllPools();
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
    private static TracerProvider? CriarRastreamento()
    {
        var configuracao = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AdicionarFontesApiCondominio()
            .Build();
        var endpoint = configuracao[$"{TelemetriaOptions.Secao}:{nameof(TelemetriaOptions.OtlpEndpoint)}"];
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            ? Sdk.CreateTracerProviderBuilder().AddSource(Instrumentacao.Nome).AddOtlpExporter(o => o.Endpoint = uri).Build()
            : null;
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
