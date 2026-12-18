using System.Diagnostics;
using System.Net;
using APICondominio.Tests.Comum;
using OpenTelemetry.Metrics;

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
            Assert.Contains(Spans(api, "destino.gravar"), g => g.TraceId == raiz.TraceId && g.ParentSpanId == raiz.SpanId);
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
        Assert.Equal("criado", criado.GetTagItem("resultado"));
        Assert.Equal("existente", existente.GetTagItem("resultado"));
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
