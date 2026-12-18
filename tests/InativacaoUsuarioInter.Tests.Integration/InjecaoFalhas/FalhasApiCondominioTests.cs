using System.Diagnostics;
using InativacaoUsuarioInter.Service.Ciclo;
using InativacaoUsuarioInter.Service.Estado;
using InativacaoUsuarioInter.Tests.Comum;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace InativacaoUsuarioInter.Tests.Integration.InjecaoFalhas;

/// <summary>
/// Feature 003 T053 — falhas da APICondominio vistas pelo Inter, com a API real, o <see cref="ProxyTcpFalhas"/> e o
/// injetor de respostas (specs/003-api-condominio/contracts/entrega-inter.md "Tratamento das respostas", research R-10,
/// CA-18, CA-19, SC-003, SC-003a). Em todos os casos nenhum arquivo sai de <c>Output</c> sem <c>Entregue</c>.
/// </summary>
public sealed class FalhasApiCondominioTests(SqlServerFixture sql)
{
    private const string Arquivo = "20261218100000.txt";
    private const string Conteudo = "22222222222,1,Maria\r\n";
    private static readonly TimeSpan PausaCircuito = TimeSpan.FromSeconds(5.5);

    private static async Task<Cenario> CriarAsync(
        SqlServerFixture sql,
        Action<AmbienteTeste>? ajustar = null,
        Action<IServiceCollection>? servicos = null,
        IReadOnlyDictionary<string, string?>? configuracaoApi = null,
        params string[] cpfs)
    {
        var cenario = await Cenario.CriarAsync(
            sql,
            ajustarAmbiente: a =>
            {
                a.UsarRelogioSimulado();
                ajustar?.Invoke(a);
            },
            ajustarServicos: servicos,
            cancelamento: TestContext.Current.CancellationToken,
            comApi: true,
            configuracaoApi: configuracaoApi);
        foreach (var cpf in cpfs.Length == 0 ? ["22222222222"] : cpfs)
        {
            await cenario.Banco.InserirUsuarioAsync(cpf, 0, cancelamento: TestContext.Current.CancellationToken);
        }

        return cenario;
    }

    /// <summary>
    /// Proxy entre o Inter e a API do cenário (criado quando o ambiente é ajustado, já com a porta da API). As falhas são
    /// injetadas depois da sonda do ciclo, por <see cref="GatilhoPonto"/>, para atingir o envio.
    /// </summary>
    private sealed class ViaProxy : IAsyncDisposable
    {
        private ProxyTcpFalhas? _proxy;

        public ProxyTcpFalhas Proxy => _proxy ?? throw new InvalidOperationException("Proxy ainda não criado.");

        public void Aplicar(AmbienteTeste ambiente)
        {
            var porta = new Uri(ambiente.Configuracao["APICondominio:BaseUrl"]!).Port;
            _proxy = ProxyTcpFalhas.Iniciar("127.0.0.1", porta);
            ambiente.UsarEnderecoApi(FormattableString.Invariant($"https://127.0.0.1:{_proxy.Porta}"));
        }

        public ValueTask DisposeAsync() => _proxy?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    private static async Task<string?[]> UltimasFalhasAsync(Cenario cenario)
    {
        await using var diario = new SqliteConnection(
            $"Data Source={Path.Combine(cenario.Ambiente.DiretorioEstado, ArmazenamentoEstadoSqlite.NomeArquivo)};Pooling=False;Mode=ReadOnly");
        await diario.OpenAsync(TestContext.Current.CancellationToken);
        await using var comando = diario.CreateCommand();
        comando.CommandText = "SELECT ultima_falha FROM entrega WHERE estado <> 'Entregue' ORDER BY nome_output;";
        var falhas = new List<string?>();
        await using var leitor = await comando.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await leitor.ReadAsync(TestContext.Current.CancellationToken))
        {
            falhas.Add(leitor.IsDBNull(0) ? null : leitor.GetString(0));
        }

        return [.. falhas];
    }

    private static async Task AssertPendenteAsync(Cenario cenario, string ultimaFalha, params string[] nomes)
    {
        var esperados = nomes.Length == 0 ? [Arquivo] : nomes;
        Assert.Equal(esperados, cenario.Ambiente.Arquivos("Output"));
        Assert.Equal(esperados.Length, await cenario.Obter<IArmazenamentoEstado>().ContarEntregasPendentesAsync(TestContext.Current.CancellationToken));
        Assert.All(await UltimasFalhasAsync(cenario), f => Assert.Equal(ultimaFalha, f));
    }

    private static async Task AssertEntregueAsync(Cenario cenario, params string[] nomes)
    {
        var esperados = nomes.Length == 0 ? [Arquivo] : nomes;
        Assert.Equal(esperados, cenario.ApiObrigatoria.ArquivosEntrada());
        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
        Assert.Equal(0, await cenario.Obter<IArmazenamentoEstado>().ContarEntregasPendentesAsync(TestContext.Current.CancellationToken));
    }

    private static async Task EsperarAsync(Func<bool> condicao, TimeSpan limite)
    {
        var cronometro = Stopwatch.StartNew();
        while (!condicao())
        {
            Assert.True(cronometro.Elapsed < limite, "Condição não atingida a tempo.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Latencia_acima_do_timeout_eh_transitoria_e_o_arquivo_fica_em_Output()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var via = new ViaProxy();
        await using var cenario = await CriarAsync(
            sql,
            a =>
            {
                via.Aplicar(a);
                a.Configuracao["Resiliencia:Replicacao:TimeoutOperacaoSegundos"] = "1";
            },
            s => s.AddSingleton<IPontoFalha>(new GatilhoPonto(PontoFalha.AposRegistrarResultado, 1, () => via.Proxy.InjetarLatencia(1500))));
        var api = cenario.ApiObrigatoria;
        var proxy = via.Proxy;
        cenario.Ambiente.Depositar(Arquivo, Conteudo);

        await cenario.CicloAsync(ct);

        await AssertPendenteAsync(cenario, "Timeout");
        Assert.Equal([Arquivo], cenario.Ambiente.Arquivos("Processed"));

        proxy.Restaurar();
        await Task.Delay(PausaCircuito, ct);
        await cenario.CicloAsync(ct);

        Assert.Equal([Arquivo], api.ArquivosEntrada());
        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
    }

    [Fact]
    public async Task CA18_SC003_API_parada_abre_o_circuito_preserva_a_pendencia_e_entrega_em_ate_2_ciclos_ao_voltar()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(sql, cpfs: ["22222222222", "33333333333"]);
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        await cenario.ApiObrigatoria.PararAsync();

        await cenario.CicloAsync(ct);

        // O ciclo seguiu: a inativação aconteceu e o histórico foi gravado; só a entrega ficou pendente.
        Assert.Single(cenario.Ambiente.LinhasLog("Logs"));
        Assert.Equal([Arquivo], cenario.Ambiente.Arquivos("Processed"));
        Assert.Equal([Arquivo], cenario.Ambiente.Arquivos("Output"));
        Assert.Equal(1, await cenario.Obter<IArmazenamentoEstado>().ContarEntregasPendentesAsync(ct));
        var saude = await File.ReadAllTextAsync(Path.Combine(cenario.Ambiente.DiretorioEstado, "saude.json"), ct);
        Assert.Contains("\"Indisponivel\"", saude, StringComparison.Ordinal);

        // Outro arquivo chega com a API fora: é processado normalmente.
        cenario.Ambiente.Depositar("20261218100500.txt", "33333333333,2,Carlos\r\n");
        await cenario.CicloAsync(ct);
        Assert.Equal(2, cenario.Ambiente.LinhasLog("Logs").Length);
        Assert.Equal(2, cenario.Ambiente.Arquivos("Output").Length);

        await cenario.ApiObrigatoria.IniciarAsync(ct);
        await Task.Delay(PausaCircuito, ct);
        await cenario.CicloAsync(ct);
        if (cenario.Ambiente.Arquivos("Output").Length > 0)
        {
            await cenario.CicloAsync(ct);
        }

        await AssertEntregueAsync(cenario, Arquivo, "20261218100500.txt");
        Assert.Equal(2, cenario.Ambiente.LinhasLog("Logs").Length);
    }

    [Fact]
    public async Task Corte_da_conexao_no_meio_do_envio_eh_transitorio_e_o_reenvio_recebe_200()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var via = new ViaProxy();
        await using var cenario = await CriarAsync(sql, via.Aplicar);
        var api = cenario.ApiObrigatoria;
        var proxy = via.Proxy;
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        api.Injetor.AtrasoAposGravacao = TimeSpan.FromSeconds(3);

        var ciclo = cenario.CicloAsync(ct);
        await EsperarAsync(() => File.Exists(Path.Combine(api.InputFolder, Arquivo)), TimeSpan.FromSeconds(20));
        proxy.Cortar();
        await ciclo;

        await AssertPendenteAsync(cenario, "Conexao");

        proxy.Restaurar();
        api.Injetor.AtrasoAposGravacao = TimeSpan.Zero;
        await Task.Delay(PausaCircuito, ct);
        await cenario.CicloAsync(ct);

        await AssertEntregueAsync(cenario);
        Assert.EndsWith("resultado=IDENTICO", api.LerAuditoria()[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Endereco_que_nao_completa_a_conexao_falha_no_timeout_de_conexao_como_Timeout()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var via = new ViaProxy();
        await using var cenario = await CriarAsync(
            sql,
            a =>
            {
                via.Aplicar(a);
                a.Configuracao["Resiliencia:Replicacao:TimeoutConexaoSegundos"] = "1";
            },
            s => s.AddSingleton<IPontoFalha>(new GatilhoPonto(PontoFalha.AposRegistrarResultado, 1, () => via.Proxy.Silenciar())));
        var api = cenario.ApiObrigatoria;
        cenario.Ambiente.Depositar(Arquivo, Conteudo);

        var cronometro = Stopwatch.StartNew();
        await cenario.CicloAsync(ct);
        cronometro.Stop();

        await AssertPendenteAsync(cenario, "Timeout");
        Assert.Empty(api.ArquivosEntrada());

        // 1 tentativa + 3 retentativas de até 1 s cada, mais o atraso entre elas: muito abaixo do timeout de operação (10 s × 4).
        Assert.True(cronometro.Elapsed < TimeSpan.FromSeconds(15), $"Ciclo levou {cronometro.Elapsed}.");
    }

    [Fact]
    public async Task Erro_503_intermitente_eh_transitorio_e_a_retentativa_entrega_no_mesmo_ciclo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(sql);
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        var api = cenario.ApiObrigatoria;
        api.Injetor.ForcarStatus(503, vezes: 1);

        await cenario.CicloAsync(ct);

        await AssertEntregueAsync(cenario);
        Assert.Equal(2, api.Injetor.Requisicoes);
    }

    [Fact]
    public async Task Erro_503_persistente_fica_pendente_com_Http503()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(sql);
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        var api = cenario.ApiObrigatoria;
        api.Injetor.ForcarStatus(503, vezes: 100);

        await cenario.CicloAsync(ct);

        await AssertPendenteAsync(cenario, "Http503");
        Assert.Empty(api.ArquivosEntrada());

        api.Injetor.Limpar();
        await Task.Delay(PausaCircuito, ct);
        await cenario.CicloAsync(ct);
        await AssertEntregueAsync(cenario);
    }

    [Fact]
    public async Task CA19_SC003a_token_errado_no_Inter_tenta_no_maximo_1_vez_por_hora_e_entrega_apos_a_correcao_sem_reiniciar()
    {
        var ct = TestContext.Current.CancellationToken;
        const string tokenDoInter = "token-rotacionado-no-Inter-ainda-nao-na-API-0123456789";
        await using var cenario = await CriarAsync(
            sql, a => a.Configuracao["APICondominio:Token"] = tokenDoInter, cpfs: ["22222222222", "33333333333"]);
        var api = cenario.ApiObrigatoria;
        var relogio = cenario.Ambiente.Relogio!;
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        cenario.Ambiente.Depositar("20261218100500.txt", "33333333333,2,Carlos\r\n");

        await cenario.CicloAsync(ct);

        // 401: a fila inteira é suspensa; só uma requisição chegou à API e só ela tem falha registrada.
        Assert.Equal([Arquivo, "20261218100500.txt"], cenario.Ambiente.Arquivos("Output"));
        Assert.Equal(1, api.Injetor.Requisicoes);
        Assert.Equal(["Recusada401"], (await UltimasFalhasAsync(cenario)).OfType<string>());

        for (var minuto = 10; minuto < 60; minuto += 10)
        {
            relogio.Advance(TimeSpan.FromMinutes(10));
            await cenario.CicloAsync(ct);
        }

        Assert.Equal(1, api.Injetor.Requisicoes);

        // Passada 1 h, uma única sonda: ainda 401 (a API nunca chega a 5 falhas em 15 min, então nunca responde 429).
        relogio.Advance(TimeSpan.FromMinutes(10));
        await cenario.CicloAsync(ct);
        Assert.Equal(2, api.Injetor.Requisicoes);
        Assert.All(api.LerAuditoria(), l => Assert.EndsWith("resultado=NAO_AUTORIZADO", l, StringComparison.Ordinal));

        // O operador corrige o token na API (reinício só da API); o Inter não é reiniciado.
        await api.PararAsync();
        api.Reconfigurar("Autenticacao:TokenAcesso", tokenDoInter);
        await api.IniciarAsync(ct);
        await cenario.CicloAsync(ct);
        Assert.Equal(2, cenario.Ambiente.Arquivos("Output").Length);

        relogio.Advance(TimeSpan.FromMinutes(60));
        await cenario.CicloAsync(ct);

        await AssertEntregueAsync(cenario, Arquivo, "20261218100500.txt");
        Assert.DoesNotContain(api.LerAuditoria(), l => !l.EndsWith("resultado=NAO_AUTORIZADO", StringComparison.Ordinal)
            && !l.EndsWith("resultado=CRIADO", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Erro_413_reagenda_so_o_arquivo_grande_para_60_min()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(
            sql,
            configuracaoApi: new Dictionary<string, string?> { ["Recebimento:TamanhoMaximoBytes"] = "1024" },
            cpfs: ["22222222222", "33333333333"]);
        var api = cenario.ApiObrigatoria;
        var relogio = cenario.Ambiente.Relogio!;
        cenario.Ambiente.Depositar(Arquivo, $"22222222222,1,{new string('M', 1200)}\r\n");
        cenario.Ambiente.Depositar("20261218100500.txt", "33333333333,2,Carlos\r\n");

        await cenario.CicloAsync(ct);

        Assert.Equal(["20261218100500.txt"], api.ArquivosEntrada());
        await AssertPendenteAsync(cenario, "Recusada413");
        var requisicoes = api.Injetor.Requisicoes;

        relogio.Advance(TimeSpan.FromMinutes(59));
        await cenario.CicloAsync(ct);
        Assert.Equal(requisicoes, api.Injetor.Requisicoes);

        relogio.Advance(TimeSpan.FromMinutes(1));
        await cenario.CicloAsync(ct);
        Assert.Equal(requisicoes + 1, api.Injetor.Requisicoes);
        await AssertPendenteAsync(cenario, "Recusada413");
    }

    [Fact]
    public async Task Erro_409_espera_e_entrega_depois_que_o_arquivo_anterior_sai_do_InputFolder()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(sql);
        var api = cenario.ApiObrigatoria;
        Directory.CreateDirectory(api.InputFolder);
        var anterior = Path.Combine(api.InputFolder, Arquivo);
        await File.WriteAllTextAsync(anterior, "33333333333,9,Outro conteudo\r\n", ct);
        cenario.Ambiente.Depositar(Arquivo, Conteudo);

        await cenario.CicloAsync(ct);
        await AssertPendenteAsync(cenario, "DestinoOcupado");
        Assert.Equal(1, api.Injetor.Requisicoes);

        // No máximo 1 tentativa por ciclo, enquanto o arquivo anterior estiver lá.
        await cenario.CicloAsync(ct);
        Assert.Equal(2, api.Injetor.Requisicoes);
        await AssertPendenteAsync(cenario, "DestinoOcupado");

        File.Delete(anterior);
        await cenario.CicloAsync(ct);

        await AssertEntregueAsync(cenario);
        Assert.Equal(Conteudo, await File.ReadAllTextAsync(anterior, ct));
    }

    [Fact]
    public async Task Erro_429_respeita_o_Retry_After()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(sql);
        var api = cenario.ApiObrigatoria;
        var relogio = cenario.Ambiente.Relogio!;
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        api.Injetor.ForcarStatus(429, vezes: 1, retryAfterSegundos: 120);

        await cenario.CicloAsync(ct);
        await AssertPendenteAsync(cenario, "Adiada429");

        relogio.Advance(TimeSpan.FromSeconds(119));
        await cenario.CicloAsync(ct);
        Assert.Equal(1, api.Injetor.Requisicoes);

        relogio.Advance(TimeSpan.FromSeconds(1));
        await cenario.CicloAsync(ct);
        await AssertEntregueAsync(cenario);
    }

    [Fact]
    public async Task Timeout_depois_da_gravacao_reenvia_recebe_200_e_fica_Entregue_sem_segundo_arquivo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(sql, a => a.Configuracao["Resiliencia:Replicacao:TimeoutOperacaoSegundos"] = "1");
        var api = cenario.ApiObrigatoria;
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        api.Injetor.AtrasoAposGravacao = TimeSpan.FromSeconds(2);

        await cenario.CicloAsync(ct);

        await AssertPendenteAsync(cenario, "Timeout");
        Assert.Equal([Arquivo], api.ArquivosEntrada());

        api.Injetor.AtrasoAposGravacao = TimeSpan.Zero;
        await Task.Delay(PausaCircuito, ct);
        await cenario.CicloAsync(ct);

        await AssertEntregueAsync(cenario);
        var auditoria = api.LerAuditoria();
        Assert.Single(auditoria, l => l.EndsWith("resultado=CRIADO", StringComparison.Ordinal));
        Assert.EndsWith("resultado=IDENTICO", auditoria[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(400, "Recusada400")]
    [InlineData(401, "Recusada401")]
    public async Task Reinicio_do_servico_com_entrega_em_espera_tenta_no_primeiro_ciclo(int status, string ultimaFalha)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarAsync(sql);
        var api = cenario.ApiObrigatoria;
        var relogio = cenario.Ambiente.Relogio!;
        cenario.Ambiente.Depositar(Arquivo, Conteudo);
        api.Injetor.ForcarStatus(status, vezes: 1);

        await cenario.CicloAsync(ct);
        await AssertPendenteAsync(cenario, ultimaFalha);

        relogio.Advance(TimeSpan.FromMinutes(10));
        await cenario.CicloAsync(ct);
        Assert.Equal(1, api.Injetor.Requisicoes);

        await cenario.ReiniciarAsync();
        await cenario.CicloAsync(ct);

        await AssertEntregueAsync(cenario);
        Assert.Equal(2, api.Injetor.Requisicoes);
    }
}
