using System.Diagnostics;
using System.Net;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using APICondominio.Tests.Contract;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.InjecaoFalhas;

/// <summary>
/// T123 — corpos lentos e espera por vaga têm prazo, <c>Recebimento:TimeoutRecepcaoSegundos</c> (Princípios II e VI, R-15).
/// Ambiente <c>Development</c>: o injetor do <c>Testing</c> leria o formulário antes do endpoint.
/// </summary>
public sealed class EnvioLentoTests
{
    private const string Dados = "12345678901;1;Maria Eduarda";
    private static readonly TimeSpan Limite = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task T123_vagas_ocupadas_por_corpos_lentos_sao_liberadas_no_prazo_e_o_envio_valido_eh_aceito()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await IniciarAsync(prazoSegundos: 2, vagas: 3, ct);
        var concorrencia = api.Obter<LimitadorConcorrencia>();

        var lentos = Enumerable.Range(0, 3)
            .Select(_ => ClienteLento.EnviarAsync(api.BaseHttps, "/api/arquivos", Limite, cancelamento: ct))
            .ToArray();
        await EsperarAsync(() => concorrencia.EmExecucao == 3, ct);
        await Task.Delay(500, ct);

        // Chega com todas as vagas ocupadas: espera na fila e é atendido quando o prazo dos lentos termina.
        using var valido = await api.EnviarAsync("valido.txt", Dados, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Created, valido.StatusCode);
        foreach (var resposta in await Task.WhenAll(lentos))
        {
            Assert.Equal(503, resposta.Status);
            Assert.Contains("\"resultado\":\"INDISPONIVEL\"", resposta.Texto, StringComparison.Ordinal);
            Assert.Contains("\"codigo\":\"SOBRECARGA\"", resposta.Texto, StringComparison.Ordinal);
            Assert.Contains("Retry-After: 5\r\n", resposta.Texto, StringComparison.OrdinalIgnoreCase);
        }

        await EsperarAsync(() => concorrencia.EmExecucao == 0, ct);
        Assert.Equal(["valido.txt"], api.ArquivosEntrada());
        var auditoria = api.LerAuditoria();
        Assert.Equal(4, auditoria.Length);
        Assert.Equal(3, auditoria.Count(l => l.EndsWith("| arquivo=- | sha256=- | resultado=INDISPONIVEL", StringComparison.Ordinal)));
        Assert.Single(auditoria, l => l.EndsWith("resultado=CRIADO", StringComparison.Ordinal));
        AssertTelemetria(api, "recebimento.integracao", "integracao", esperados: 3);
    }

    [Fact]
    public async Task T123_espera_por_vaga_termina_no_prazo_com_503_e_o_reenvio_eh_aceito()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await IniciarAsync(prazoSegundos: 1, vagas: 1, ct, ponto);
        ponto.Segurar();
        var primeiro = api.EnviarAsync("primeiro.txt", Dados, api.Token, cancelamento: ct);
        Assert.True(await ponto.EsperarChegadaAsync(Limite));
        var cronometro = Stopwatch.StartNew();

        try
        {
            using var naFila = await api.EnviarAsync("segundo.txt", Dados, api.Token, cancelamento: ct);

            await ApiArquivosContratoTests.AssertRespostaAsync(
                naFila, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "SOBRECARGA", ct);
            Assert.Equal(TimeSpan.FromSeconds(5), naFila.Headers.RetryAfter?.Delta);
            Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
        }
        finally
        {
            ponto.Liberar();
        }

        Assert.EndsWith("| arquivo=- | sha256=- | resultado=INDISPONIVEL", api.LerAuditoria()[0], StringComparison.Ordinal);
        AssertTelemetria(api, "recebimento.integracao", "integracao", esperados: 1);
        using var respostaPrimeiro = await primeiro;
        Assert.Equal(HttpStatusCode.Created, respostaPrimeiro.StatusCode);
        using var reenvio = await api.EnviarAsync("segundo.txt", Dados, api.Token, cancelamento: ct);
        Assert.Equal(HttpStatusCode.Created, reenvio.StatusCode);
        Assert.Equal(["primeiro.txt", "segundo.txt"], api.ArquivosEntrada());
    }

    [Fact]
    public async Task T123_corpo_parado_que_o_servidor_encerra_com_408_tambem_eh_transitorio()
    {
        // Prazo da aplicação longo: quem desiste antes é o Kestrel (taxa mínima de dados, 5 s de tolerância).
        var ct = TestContext.Current.CancellationToken;
        await using var api = await IniciarAsync(prazoSegundos: 60, vagas: 1, ct);

        var resposta = await ClienteLento.EnviarAsync(api.BaseHttps, "/api/arquivos", TimeSpan.FromSeconds(40), gotejar: false, cancelamento: ct);

        Assert.Equal(503, resposta.Status);
        Assert.Contains("\"codigo\":\"SOBRECARGA\"", resposta.Texto, StringComparison.Ordinal);
        Assert.EndsWith("resultado=INDISPONIVEL", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        AssertTelemetria(api, "recebimento.integracao", "integracao", esperados: 1);
    }

    [Fact]
    public async Task T123_upload_lento_termina_no_prazo_com_auditoria_e_telemetria()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await IniciarAsync(prazoSegundos: 1, vagas: 1, ct);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();

        var resposta = await ClienteLento.EnviarAsync(
            api.BaseHttps, "/", Limite, cookie: navegador.Cookies.GetCookieHeader(api.BaseHttps), cancelamento: ct);

        Assert.Equal(200, resposta.Status);
        Assert.Contains("Tente novamente; se persistir, contate o suporte", resposta.Texto, StringComparison.Ordinal);
        var linha = Assert.Single(api.LerAuditoria());
        Assert.Contains("| upload | usuario=Admin |", linha, StringComparison.Ordinal);
        Assert.EndsWith("resultado=INDISPONIVEL", linha, StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
        AssertTelemetria(api, "recebimento.upload", "upload", esperados: 1);
    }

    [Fact]
    public async Task T123_formulario_anonimo_de_login_lento_tambem_termina_no_prazo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await IniciarAsync(prazoSegundos: 1, vagas: 1, ct);

        var cronometro = Stopwatch.StartNew();

        var resposta = await ClienteLento.EnviarAsync(api.BaseHttps, "/Login", Limite, cancelamento: ct);

        // Antes dos 5 s de tolerância do Kestrel: quem encerra é o prazo da aplicação.
        Assert.Equal(400, resposta.Status);
        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(4.5));
    }

    private static Task<FabricaApi> IniciarAsync(int prazoSegundos, int vagas, CancellationToken ct, PontoFalhaControlado? ponto = null) =>
        FabricaApi.IniciarAsync(
            o =>
            {
                o.Ambiente = "Development";
                o.Configuracao["Recebimento:MaxConcorrencia"] = vagas.ToString(System.Globalization.CultureInfo.InvariantCulture);
                o.Configuracao["Recebimento:TimeoutRecepcaoSegundos"] = prazoSegundos.ToString(System.Globalization.CultureInfo.InvariantCulture);
                o.Configuracao["Desligamento:TimeoutSegundos"] = (prazoSegundos + 35).ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (ponto is not null)
                {
                    o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
                }
            },
            cancelamento: ct);

    /// <summary>Spans raiz das tentativas encerradas pelo prazo: <c>transitoria</c> e <c>SOBRECARGA</c>, e as métricas.</summary>
    private static void AssertTelemetria(FabricaApi api, string span, string canal, int esperados)
    {
        api.ColetarTelemetria();
        var encerradas = api.Spans.Copia()
            .Where(s => s.DisplayName == span && (string?)s.GetTagItem("status_detalhado") == "SOBRECARGA")
            .ToList();
        Assert.Equal(esperados, encerradas.Count);
        Assert.All(encerradas, s => Assert.Equal("transitoria", s.GetTagItem("resultado")));
        Assert.True(MetricasTeste.Tem(api, "recebimentos", canal, "INDISPONIVEL"));
        Assert.True(MetricasTeste.Tem(api, "recebimento.duracao", canal, "INDISPONIVEL"));
    }

    private static async Task EsperarAsync(Func<bool> condicao, CancellationToken ct)
    {
        var limite = DateTime.UtcNow.AddSeconds(10);
        while (!condicao())
        {
            Assert.True(DateTime.UtcNow < limite, "A condição esperada não foi atingida em 10 s.");
            await Task.Delay(20, ct);
        }
    }
}
