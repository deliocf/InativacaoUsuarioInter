using System.Diagnostics;
using System.Net;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace APICondominio.Tests.Integration;

/// <summary>T029 — spans, métricas e sigilo da telemetria do recebimento (Princípio IV, SC-007).</summary>
public sealed class TelemetriaRecebimentoTests
{
    private const string Fonte = "APICondominio";

    [Fact]
    public async Task Recebimento_tem_span_raiz_com_atributos_e_span_de_gravacao()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        (await api.EnviarAsync("a.txt", "x", api.Token, cancelamento: ct)).Dispose();
        (await api.EnviarAsync("a.txt", "x", api.Token, cancelamento: ct)).Dispose();
        api.ColetarTelemetria();

        var raizes = Spans(api, "recebimento.integracao");
        Assert.Equal(2, raizes.Length);
        Assert.Equal([201, 200], raizes.Select(s => Convert.ToInt32(s.GetTagItem("http.response.status_code"), System.Globalization.CultureInfo.InvariantCulture)));
        foreach (var raiz in raizes)
        {
            Assert.Equal(default, raiz.ParentSpanId);
            Assert.Equal(ActivityKind.Server, raiz.Kind);
            Assert.Equal("integracao", raiz.GetTagItem("canal"));
            Assert.Equal("a.txt", raiz.GetTagItem("arquivo"));
            Assert.Equal("sucesso", raiz.GetTagItem("resultado"));
            Assert.Matches("^[0-9a-f]{64}$", Assert.IsType<string>(raiz.GetTagItem("idempotency_key")));
            var gravacao = Assert.Single(Spans(api, "destino.gravar"), g => g.TraceId == raiz.TraceId && g.ParentSpanId == raiz.SpanId);

            // T095, Princípio IV: resultado e tentativa também no span da chamada ao sistema de arquivos.
            Assert.Equal("sucesso", gravacao.GetTagItem("resultado"));
            Assert.Equal(1, Convert.ToInt32(gravacao.GetTagItem("tentativa"), System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public async Task Traceparent_recebido_nao_vira_pai()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        cliente.DefaultRequestHeaders.Add("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");

        (await api.EnviarAsync("a.txt", "x", api.Token, cliente: cliente, cancelamento: ct)).Dispose();
        api.ColetarTelemetria();

        var raiz = Assert.Single(Spans(api, "recebimento.integracao"));
        Assert.NotEqual("0af7651916cd43dd8448eb211c80319c", raiz.TraceId.ToHexString());
        Assert.Equal(default, raiz.ParentSpanId);
    }

    [Fact]
    public async Task Metricas_de_recebimento_sao_emitidas()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        (await api.EnviarAsync("a.txt", "x", api.Token, cancelamento: ct)).Dispose();
        (await api.EnviarAsync("b.txt", "x", "errado", cancelamento: ct)).Dispose();
        api.ColetarTelemetria();

        var nomes = api.Metricas.Copia().Select(m => m.Name).ToHashSet();
        Assert.Contains("recebimentos", nomes);
        Assert.Contains("recebimento.duracao", nomes);
        var resultados = api.Metricas.Copia().Where(m => m.Name == "recebimentos")
            .SelectMany(Pontos)
            .Select(p => Tag(p, "resultado"))
            .ToHashSet();
        Assert.Contains("CRIADO", resultados);
        Assert.Contains("NAO_AUTORIZADO", resultados);
    }

    [Fact]
    public async Task Nenhum_span_log_ou_metrica_contem_token_conteudo_ou_IP()
    {
        var ct = TestContext.Current.CancellationToken;
        const string ip = "203.0.113.77";
        const string conteudo = "CONTEUDO-SIGILOSO-DA-TELEMETRIA";
        const string tokenTentado = "token-tentado-sigiloso-da-telemetria";
        await using var api = await FabricaApi.IniciarAsync(o => o.Configuracao["Rede:ProxiesConfiaveis:0"] = "127.0.0.1", cancelamento: ct);

        (await api.EnviarAsync("a.txt", conteudo, api.Token, ip, cancelamento: ct)).Dispose();
        (await api.EnviarAsync("a.txt", conteudo + "2", api.Token, ip, cancelamento: ct)).Dispose();
        for (var i = 0; i < 6; i++)
        {
            (await api.EnviarAsync("b.txt", conteudo, tokenTentado, ip, cancelamento: ct)).Dispose();
        }

        api.ColetarTelemetria();

        Assert.Contains(api.LerAuditoria(), l => l.Contains($"| origem={ip} |", StringComparison.Ordinal));
        var textos = new List<string>(api.Logs.Entradas);
        foreach (var span in api.Spans.Copia())
        {
            textos.Add(span.DisplayName);
            textos.AddRange(span.TagObjects.Select(t => $"{t.Key}={t.Value}"));
            textos.AddRange(span.Events.Select(e => e.Name));
        }

        foreach (var metrica in api.Metricas.Copia())
        {
            foreach (var ponto in Pontos(metrica))
            {
                foreach (var tag in ponto.Tags)
                {
                    textos.Add($"{tag.Key}={tag.Value}");
                }
            }
        }

        Assert.NotEmpty(textos);
        foreach (var texto in textos)
        {
            Assert.DoesNotContain(api.Token, texto, StringComparison.Ordinal);
            Assert.DoesNotContain(tokenTentado, texto, StringComparison.Ordinal);
            Assert.DoesNotContain(conteudo, texto, StringComparison.Ordinal);
            Assert.DoesNotContain(ip, texto, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Limpeza_de_temporarios_abre_span_raiz_com_resultado()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        Activity? span = null;
        var limite = DateTime.UtcNow.AddSeconds(10);
        while (span is null && DateTime.UtcNow < limite)
        {
            api.ColetarTelemetria();
            span = Spans(api, "manutencao.limpar_temporarios").FirstOrDefault();
            await Task.Delay(50, ct);
        }

        Assert.NotNull(span);
        Assert.Equal(default, span.ParentSpanId);
        Assert.Equal("sucesso", span.GetTagItem("resultado"));
        Assert.NotNull(span.GetTagItem("arquivos_removidos"));
    }

    [Fact]
    public async Task Seed_abre_span_raiz_identidade_seed_com_resultado()
    {
        // O comando de recuperação (identidade.gerar_recuperacao) é coberto em RecuperacaoTests (sem servidor web).
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        api.ColetarTelemetria();
        var criado = Assert.Single(Spans(api, "identidade.seed"));

        await api.PararAsync();
        api.Spans.Clear();
        await api.IniciarAsync(ct);
        api.ColetarTelemetria();
        var existente = Assert.Single(Spans(api, "identidade.seed"));

        Assert.Equal(default, criado.ParentSpanId);
        Assert.Equal("sucesso", criado.GetTagItem("resultado"));
        Assert.Equal("criado", criado.GetTagItem("status_detalhado"));
        Assert.Equal("sucesso", existente.GetTagItem("resultado"));
        Assert.Equal("existente", existente.GetTagItem("status_detalhado"));
    }

    [Fact]
    public async Task T130_consultas_ao_destino_na_partida_e_na_saude_tem_span_com_sucesso_e_com_falha()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();
        var partida = await EsperarSpanAsync(api, "partida.preparar_destino", ct);
        Assert.Equal(default, partida.ParentSpanId);
        AssertSpan(partida, "sucesso", "EXISTENTE");

        (await navegador.GetAsync("/saude")).Dispose();
        (await navegador.GetAsync("/saude/detalhe")).Dispose();
        AssertSpan(await EsperarSpanAsync(api, "destino.consultar", ct), "sucesso", "DISPONIVEL");
        AssertSpan(await EsperarSpanAsync(api, "destino.sondar_escrita", ct), "sucesso", "DISPONIVEL");

        api.Spans.Clear();
        Directory.Delete(api.InputFolder, recursive: true);
        (await navegador.GetAsync("/saude")).Dispose();
        (await navegador.GetAsync("/saude/detalhe")).Dispose();
        AssertSpan(await EsperarSpanAsync(api, "destino.consultar", ct), "transitoria", "PASTA_AUSENTE");
        AssertSpan(await EsperarSpanAsync(api, "destino.sondar_escrita", ct), "transitoria", nameof(DirectoryNotFoundException));
    }

    [Fact]
    public async Task T130_destino_parado_gera_um_span_por_verificacao_e_termina_no_prazo_como_transitoria()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Saude:TimeoutSegundos"] = "1";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        using var cliente = api.CriarCliente();
        ponto.Travar(PontoFalhaApi.ConsultaDestino);

        // Cinco requisições compartilham a mesma consulta presa: um span, encerrado no prazo, com ela ainda presa.
        var respostas = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => cliente.GetAsync("/saude", ct)));

        Assert.All(respostas, r => Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode));
        foreach (var resposta in respostas)
        {
            resposta.Dispose();
        }

        var span = await EsperarSpanAsync(api, "destino.consultar", ct);
        AssertSpan(span, "transitoria", nameof(TimeoutException));
        Assert.InRange(span.Duration, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(true, "transitoria", nameof(TimeoutException))]
    [InlineData(false, "definitiva", "PASTA_AUSENTE")]
    public async Task T130_partida_sem_acesso_ao_destino_termina_o_span_classificado(bool parado, string resultado, string status)
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        if (parado)
        {
            ponto.Travar(PontoFalhaApi.ConsultaPartida);
        }

        var spans = new ColecaoSegura<Activity>();
        await Assert.ThrowsAnyAsync<Exception>(() => FabricaApi.IniciarAsync(
            o =>
            {
                o.CriarInputFolder = parado;
                o.Configuracao["Resiliencia:Destino:TimeoutOperacaoSegundos"] = "1";
                o.Servicos = s =>
                {
                    s.AddSingleton<IPontoFalhaApi>(ponto);
                    s.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(spans));
                };
            },
            cancelamento: ct));

        var span = Assert.Single(spans.Copia(), s => s.DisplayName == "partida.preparar_destino");
        Assert.Equal(default, span.ParentSpanId);
        AssertSpan(span, resultado, status);
    }

    private static void AssertSpan(Activity span, string resultado, string status)
    {
        Assert.Equal("apicondominio", span.GetTagItem("instancia"));
        Assert.Equal(resultado, span.GetTagItem("resultado"));
        Assert.Equal(status, span.GetTagItem("status_detalhado"));
        Assert.Equal(resultado == "sucesso" ? ActivityStatusCode.Unset : ActivityStatusCode.Error, span.Status);
    }

    /// <summary>Espera o único span <paramref name="nome"/>: ele termina em segundo plano, junto com a resposta.</summary>
    private static async Task<Activity> EsperarSpanAsync(FabricaApi api, string nome, CancellationToken ct)
    {
        var limite = DateTime.UtcNow.AddSeconds(5);
        while (Spans(api, nome).Length == 0 && DateTime.UtcNow < limite)
        {
            api.ColetarTelemetria();
            await Task.Delay(20, ct);
        }

        return Assert.Single(Spans(api, nome));
    }

    [Fact]
    public async Task T125_seed_com_base_corrompida_impede_a_partida_e_o_span_termina_como_definitiva()
    {
        var ct = TestContext.Current.CancellationToken;
        var raiz = Path.Combine(Path.GetTempPath(), "apicondominio-testes", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path.Combine(raiz, "dados"));
        await File.WriteAllTextAsync(Path.Combine(raiz, "dados", "database.db"), string.Concat(Enumerable.Repeat("isto não é uma base SQLite ", 200)), ct);
        var spans = new ColecaoSegura<Activity>();

        await Assert.ThrowsAnyAsync<Exception>(() => FabricaApi.IniciarAsync(
            o => o.Servicos = s => s.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(spans)), raiz, cancelamento: ct));

        var seed = Assert.Single(spans.Copia(), s => s.DisplayName == "identidade.seed");
        Assert.Equal("definitiva", seed.GetTagItem("resultado"));
        Assert.Equal("SQLITE_26", seed.GetTagItem("status_detalhado"));
        Assert.Equal(ActivityStatusCode.Error, seed.Status);
    }

    [Fact]
    public async Task T106_falha_inesperada_tem_span_com_resultado_metrica_e_todos_os_spans_tem_instancia()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(o => o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto), cancelamento: ct);
        (await api.EnviarAsync("a.txt", "x", api.Token, cancelamento: ct)).Dispose();
        ponto.SimularQueda();

        using var resposta = await api.EnviarAsync("b.txt", "y", api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.InternalServerError, resposta.StatusCode);
        api.ColetarTelemetria();
        var raiz = Assert.Single(Spans(api, "recebimento.integracao"), s => (string?)s.GetTagItem("arquivo") == "b.txt");

        // T120: a correlação devolvida ao cliente localiza este trace, e não o da instrumentação ASP.NET Core.
        using var corpo = System.Text.Json.JsonDocument.Parse(await resposta.Content.ReadAsStringAsync(ct));
        Assert.Equal(raiz.TraceId.ToHexString(), corpo.RootElement.GetProperty("correlacao").GetString());
        Assert.Equal("transitoria", raiz.GetTagItem("resultado"));
        Assert.Equal("ERRO_INTERNO", raiz.GetTagItem("status_detalhado"));
        Assert.Equal(500, Convert.ToInt32(raiz.GetTagItem("http.response.status_code"), System.Globalization.CultureInfo.InvariantCulture));
        var gravacao = Assert.Single(Spans(api, "destino.gravar"), g => g.ParentSpanId == raiz.SpanId);
        Assert.Equal("transitoria", gravacao.GetTagItem("resultado"));
        Assert.Equal("ERRO_INTERNO", gravacao.GetTagItem("status_detalhado"));
        Assert.Equal(1, Convert.ToInt32(gravacao.GetTagItem("tentativa"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.True(MetricasTeste.Tem(api, "recebimentos", "integracao", "FALHA"));
        Assert.True(MetricasTeste.Tem(api, "recebimento.duracao", "integracao", "FALHA"));

        // Atributo de domínio `instancia` (Princípio IV) em todos os spans da APICondominio.
        var spans = api.Spans.Copia().Where(s => s.Source.Name == Fonte).ToList();
        Assert.NotEmpty(spans);
        Assert.All(spans, s => Assert.Equal("apicondominio", s.GetTagItem("instancia")));
    }

    private static Activity[] Spans(FabricaApi api, string nome) =>
        [.. api.Spans.Copia().Where(s => s.Source.Name == Fonte && s.DisplayName == nome)];

    private static List<MetricPoint> Pontos(Metric metrica)
    {
        var pontos = new List<MetricPoint>();
        foreach (ref readonly var ponto in metrica.GetMetricPoints())
        {
            pontos.Add(ponto);
        }

        return pontos;
    }

    private static string? Tag(MetricPoint ponto, string chave)
    {
        foreach (var tag in ponto.Tags)
        {
            if (tag.Key == chave)
            {
                return tag.Value?.ToString();
            }
        }

        return null;
    }
}
