using APICondominio.Configuracao;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace APICondominio.Tests.Contract;

/// <summary>T011 — contrato de configuração da APICondominio (contracts/configuracao.md §1).</summary>
public sealed class ConfiguracaoContratoTests : IDisposable
{
    private const string TokenSecreto = "SEGREDO-CURTO-XYZ";
    private readonly string _raiz = Path.Combine(Path.GetTempPath(), "apicondominio-testes", Guid.NewGuid().ToString("N")[..12]);

    public ConfiguracaoContratoTests() => Directory.CreateDirectory(_raiz);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_raiz, recursive: true);
        }
        catch (IOException)
        {
            // Melhor esforço.
        }
    }

    [Fact]
    public void Padroes_do_contrato()
    {
        var recebimento = new RecebimentoOptions();
        var protecao = new ProtecaoOptions();
        var destino = new ResilienciaDestinoOptions();
        Assert.Equal(1_048_576, recebimento.TamanhoMaximoBytes);
        Assert.Equal(16, recebimento.MaxConcorrencia);
        Assert.Equal(32, recebimento.FilaMaxima);
        Assert.Equal(60, recebimento.LimpezaIntervaloMinutos);
        Assert.Equal(60, recebimento.IdadeMinimaTemporarioMinutos);
        Assert.Equal(5, recebimento.RetryAfterSobrecargaSegundos);
        Assert.Equal(5000, new ArmazenamentoOptions().SqliteBusyTimeoutMs);
        Assert.Equal(5, protecao.TentativasTokenInvalido);
        Assert.Equal(15, protecao.JanelaMinutos);
        Assert.Equal(15, protecao.BloqueioMinutos);
        Assert.Equal(10_000, protecao.MaxOrigensMonitoradas);
        Assert.Empty(new RedeOptions().ProxiesConfiaveis);
        Assert.Equal(30, new SessaoOptions().ExpiracaoMinutos);
        Assert.Equal(8, new SenhaOptions().TamanhoMinimo);
        Assert.Equal((3, 200, 2000, 30), (destino.MaxTentativas, destino.AtrasoBaseMs, destino.AtrasoMaximoMs, destino.TimeoutOperacaoSegundos));
        Assert.Equal((0.5, 30, 3, 60), (destino.Circuito.TaxaFalha, destino.Circuito.JanelaSegundos, destino.Circuito.MinimoChamadas, destino.Circuito.PausaSegundos));
        Assert.False(new InputFolderOptions().CriarSeAusente);
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "APICondominio"),
            new ArmazenamentoOptions().DiretorioEfetivo);
    }

    public static TheoryData<string, long, bool> FaixasRecebimento => new()
    {
        { nameof(RecebimentoOptions.TamanhoMaximoBytes), 1023, false },
        { nameof(RecebimentoOptions.TamanhoMaximoBytes), 1024, true },
        { nameof(RecebimentoOptions.TamanhoMaximoBytes), 16 * 1_048_576, true },
        { nameof(RecebimentoOptions.TamanhoMaximoBytes), (16 * 1_048_576) + 1, false },
        { nameof(RecebimentoOptions.MaxConcorrencia), 0, false },
        { nameof(RecebimentoOptions.MaxConcorrencia), 256, true },
        { nameof(RecebimentoOptions.MaxConcorrencia), 257, false },
        { nameof(RecebimentoOptions.FilaMaxima), -1, false },
        { nameof(RecebimentoOptions.FilaMaxima), 0, true },
        { nameof(RecebimentoOptions.FilaMaxima), 1025, false },
        { nameof(RecebimentoOptions.LimpezaIntervaloMinutos), 4, false },
        { nameof(RecebimentoOptions.LimpezaIntervaloMinutos), 1440, true },
        { nameof(RecebimentoOptions.LimpezaIntervaloMinutos), 1441, false },
        { nameof(RecebimentoOptions.IdadeMinimaTemporarioMinutos), 4, false },
        { nameof(RecebimentoOptions.IdadeMinimaTemporarioMinutos), 5, true },
        { nameof(RecebimentoOptions.IdadeMinimaTemporarioMinutos), 1441, false },
        { nameof(RecebimentoOptions.RetryAfterSobrecargaSegundos), 0, false },
        { nameof(RecebimentoOptions.RetryAfterSobrecargaSegundos), 300, true },
        { nameof(RecebimentoOptions.RetryAfterSobrecargaSegundos), 301, false },
    };

    [Theory]
    [MemberData(nameof(FaixasRecebimento))]
    public void Faixas_de_Recebimento(string propriedade, long valor, bool valido)
    {
        var opcoes = new RecebimentoOptions();
        var p = typeof(RecebimentoOptions).GetProperty(propriedade)!;
        p.SetValue(opcoes, Convert.ChangeType(valor, p.PropertyType, System.Globalization.CultureInfo.InvariantCulture));

        var resultado = new ValidadorRecebimento().Validate(null, opcoes);

        Assert.Equal(valido, resultado.Succeeded);
        if (!valido)
        {
            Assert.Contains("Recebimento:" + propriedade, resultado.FailureMessage, StringComparison.Ordinal);
        }
    }

    public static TheoryData<string, int, bool> FaixasProtecao => new()
    {
        { nameof(ProtecaoOptions.TentativasTokenInvalido), 0, false },
        { nameof(ProtecaoOptions.TentativasTokenInvalido), 100, true },
        { nameof(ProtecaoOptions.TentativasTokenInvalido), 101, false },
        { nameof(ProtecaoOptions.JanelaMinutos), 0, false },
        { nameof(ProtecaoOptions.JanelaMinutos), 1440, true },
        { nameof(ProtecaoOptions.BloqueioMinutos), 1441, false },
        { nameof(ProtecaoOptions.MaxOrigensMonitoradas), 99, false },
        { nameof(ProtecaoOptions.MaxOrigensMonitoradas), 1_000_000, true },
        { nameof(ProtecaoOptions.MaxOrigensMonitoradas), 1_000_001, false },
    };

    [Theory]
    [MemberData(nameof(FaixasProtecao))]
    public void Faixas_de_Protecao(string propriedade, int valor, bool valido)
    {
        var opcoes = new ProtecaoOptions();
        typeof(ProtecaoOptions).GetProperty(propriedade)!.SetValue(opcoes, valor);

        Assert.Equal(valido, new ValidadorProtecao().Validate(null, opcoes).Succeeded);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(480, true)]
    [InlineData(481, false)]
    public void Faixa_de_Sessao(int minutos, bool valido) =>
        Assert.Equal(valido, new ValidadorSessao().Validate(null, new SessaoOptions { ExpiracaoMinutos = minutos }).Succeeded);

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    public void Senha_com_tamanho_minimo_8_ou_mais(int tamanho, bool valido) =>
        Assert.Equal(valido, new ValidadorSenha().Validate(null, new SenhaOptions { TamanhoMinimo = tamanho }).Succeeded);

    [Theory]
    [InlineData(-1, 30, false)]
    [InlineData(10, 30, true)]
    [InlineData(11, 30, false)]
    [InlineData(3, 0, false)]
    [InlineData(3, 300, true)]
    [InlineData(3, 301, false)]
    public void Faixas_de_Resiliencia_Destino(int tentativas, int timeout, bool valido) =>
        Assert.Equal(valido, new ValidadorResilienciaDestino().Validate(
            null, new ResilienciaDestinoOptions { MaxTentativas = tentativas, TimeoutOperacaoSegundos = timeout }).Succeeded);

    [Theory]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(60_000, true)]
    [InlineData(60_001, false)]
    public void Faixa_de_SqliteBusyTimeoutMs(int valor, bool valido) =>
        Assert.Equal(valido, new ValidadorArmazenamento(Options.Create(new InputFolderOptions { Path = _raiz }))
            .Validate(null, new ArmazenamentoOptions { DiretorioDados = Path.Combine(Path.GetTempPath(), "x"), SqliteBusyTimeoutMs = valor }).Succeeded);

    [Fact]
    public void InputFolder_eh_obrigatoria_e_absoluta()
    {
        var validador = new ValidadorInputFolder();
        Assert.False(validador.Validate(null, new InputFolderOptions()).Succeeded);
        Assert.False(validador.Validate(null, new InputFolderOptions { Path = "relativa\\input" }).Succeeded);
        Assert.True(validador.Validate(null, new InputFolderOptions { Path = _raiz }).Succeeded);
    }

    [Fact]
    public void DiretorioDados_nao_pode_ficar_dentro_de_InputFolder()
    {
        var validador = new ValidadorArmazenamento(Options.Create(new InputFolderOptions { Path = _raiz }));

        var resultado = validador.Validate(null, new ArmazenamentoOptions { DiretorioDados = Path.Combine(_raiz, "dados") });

        Assert.False(resultado.Succeeded);
        Assert.Contains("Armazenamento:DiretorioDados", resultado.FailureMessage, StringComparison.Ordinal);
        Assert.False(validador.Validate(null, new ArmazenamentoOptions { DiretorioDados = "relativo" }).Succeeded);
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    public void Token_curto_so_eh_aceito_em_Development_e_Testing_e_a_mensagem_nunca_traz_o_valor(string ambiente, bool aceito)
    {
        var resultado = new ValidadorAutenticacao(new Ambiente(ambiente)).Validate(null, new AutenticacaoOptions { TokenAcesso = TokenSecreto });

        Assert.Equal(aceito, resultado.Succeeded);
        if (!aceito)
        {
            Assert.Contains("Autenticacao:TokenAcesso", resultado.FailureMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(TokenSecreto, resultado.FailureMessage, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Token_com_32_caracteres_eh_aceito_em_producao_e_ausente_nunca()
    {
        var validador = new ValidadorAutenticacao(new Ambiente("Production"));
        Assert.True(validador.Validate(null, new AutenticacaoOptions { TokenAcesso = new string('k', 32) }).Succeeded);
        Assert.False(validador.Validate(null, new AutenticacaoOptions { TokenAcesso = new string('k', 31) }).Succeeded);
        Assert.False(new ValidadorAutenticacao(new Ambiente("Testing")).Validate(null, new AutenticacaoOptions()).Succeeded);
        Assert.DoesNotContain("kkk", new AutenticacaoOptions { TokenAcesso = new string('k', 40) }.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Partida_falha_com_InputFolder_ausente_e_CriarSeAusente_false()
    {
        var ct = TestContext.Current.CancellationToken;

        var excecao = await Assert.ThrowsAnyAsync<Exception>(() => FabricaApi.IniciarAsync(
            o => o.CriarInputFolder = false, cancelamento: ct));

        Assert.Contains("InputFolder:Path", Mensagens(excecao), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Partida_cria_InputFolder_com_CriarSeAusente_true()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.CriarInputFolder = false;
                o.Configuracao["InputFolder:CriarSeAusente"] = "true";
            },
            cancelamento: ct);

        Assert.True(Directory.Exists(api.InputFolder));
    }

    [Fact]
    public async Task Partida_em_producao_com_token_curto_falha_sem_exibir_o_token()
    {
        var ct = TestContext.Current.CancellationToken;

        var excecao = await Assert.ThrowsAnyAsync<Exception>(() => FabricaApi.IniciarAsync(
            o =>
            {
                o.Ambiente = "Production";
                o.Configuracao["Autenticacao:TokenAcesso"] = TokenSecreto;
            },
            cancelamento: ct));

        Assert.Contains("Autenticacao:TokenAcesso", Mensagens(excecao), StringComparison.Ordinal);
        Assert.DoesNotContain(TokenSecreto, excecao.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Arquivo_externo_sobrepoe_appsettings_e_variaveis_APICONDOMINIO_sobrepoem_o_arquivo()
    {
        var appsettings = Path.Combine(_raiz, "appsettings.json");
        var externo = Path.Combine(_raiz, "appsettings.Local.json");
        File.WriteAllText(appsettings, """{ "TesteFontes": { "A": "appsettings", "B": "appsettings", "C": "appsettings" } }""");
        File.WriteAllText(externo, """{ "TesteFontes": { "A": "externo", "B": "externo" } }""");
        const string variavel = "APICONDOMINIO_TesteFontes__B";
        Environment.SetEnvironmentVariable(variavel, "variavel");
        try
        {
            var configuracao = new ConfigurationBuilder()
                .AddJsonFile(appsettings)
                .AdicionarFontesApiCondominio(nome => nome == FontesConfiguracao.VariavelArquivo ? externo : null)
                .Build();

            Assert.Equal("externo", configuracao["TesteFontes:A"]);
            Assert.Equal("variavel", configuracao["TesteFontes:B"]);
            Assert.Equal("appsettings", configuracao["TesteFontes:C"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variavel, null);
        }
    }

    [Fact]
    public void Sem_APICONDOMINIO_CONFIG_o_arquivo_externo_fica_em_ProgramData()
    {
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "APICondominio", "appsettings.Local.json"),
            FontesConfiguracao.CaminhoArquivoExterno(_ => null));
    }

    [Fact]
    public void Appsettings_publicado_so_tem_placeholders()
    {
        var texto = File.ReadAllText(Path.Combine(FabricaApi.RaizRepositorio(), "src", "APICondominio", "appsettings.json"));

        Assert.Contains("<CAMINHO_INPUT_CONDOMINIO>", texto, StringComparison.Ordinal);
        Assert.Contains("<TOKEN_GERADO_32+_CARACTERES>", texto, StringComparison.Ordinal);
    }

    private static string Mensagens(Exception excecao) => excecao switch
    {
        AggregateException agregada => string.Join('\n', agregada.InnerExceptions.Select(Mensagens)),
        _ => excecao.Message + (excecao.InnerException is { } interna ? "\n" + Mensagens(interna) : string.Empty),
    };

    private sealed class Ambiente(string nome) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = nome;

        public string ApplicationName { get; set; } = "APICondominio";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
