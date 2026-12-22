using System.Diagnostics;
using System.Net;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.InjecaoFalhas;

/// <summary>T133 — saúde com o volume de <c>Armazenamento:DiretorioDados</c> parado (Princípios II, IV e VI).</summary>
public sealed class VolumeDadosParadoTests
{
    [Fact]
    public async Task T133_saude_anonima_responde_503_no_prazo_e_as_requisicoes_compartilham_a_verificacao()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await IniciarAsync(ponto, ct);
        using var cliente = api.CriarCliente();
        ponto.Travar(PontoFalhaApi.ConsultaDados);
        var cronometro = Stopwatch.StartNew();

        var respostas = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => cliente.GetAsync("/saude", ct)));

        cronometro.Stop();
        foreach (var resposta in respostas)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
            Assert.Equal("""{"status":"indisponivel"}""", await resposta.Content.ReadAsStringAsync(ct));
            resposta.Dispose();
        }

        // Uma thread para o diretório da auditoria e uma para a base, verificadas ao mesmo tempo: um prazo só.
        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(3));
        Assert.InRange(ponto.Travadas, 1, 2);
        api.ColetarTelemetria();
        var spans = api.Spans.Copia().Where(s => s.DisplayName is "dados.consultar_auditoria" or "dados.consultar_base").ToList();
        Assert.NotEmpty(spans);
        Assert.All(spans, s => Assert.Equal(("transitoria", nameof(TimeoutException)), (s.GetTagItem("resultado"), s.GetTagItem("status_detalhado"))));

        ponto.Destravar();
        var limite = DateTime.UtcNow.AddSeconds(10);
        HttpStatusCode status;
        do
        {
            using var depois = await cliente.GetAsync("/saude", ct);
            status = depois.StatusCode;
        }
        while (status != HttpStatusCode.OK && DateTime.UtcNow < limite);
        Assert.Equal(HttpStatusCode.OK, status);
    }

    [Fact]
    public async Task T133_detalhe_mostra_auditoria_e_base_indisponiveis_no_prazo()
    {
        using var ponto = new PontoFalhaControlado();
        await using var api = await IniciarAsync(ponto, TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();
        ponto.Travar(PontoFalhaApi.ConsultaDados);
        var cronometro = Stopwatch.StartNew();

        using var resposta = await navegador.GetAsync("/saude/detalhe");

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(3));
        var html = await NavegadorTeste.HtmlAsync(resposta);
        Assert.Contains("Pasta de destino (InputFolder)</th><td>Disponível", html, StringComparison.Ordinal);
        Assert.Contains("Auditoria (log_recebimento.log)</th><td>Indisponível", html, StringComparison.Ordinal);
        Assert.Contains("Base de usuários</th><td>Indisponível", html, StringComparison.Ordinal);
    }

    private static Task<FabricaApi> IniciarAsync(PontoFalhaControlado ponto, CancellationToken ct) => FabricaApi.IniciarAsync(
        o =>
        {
            o.Configuracao["Saude:TimeoutSegundos"] = "1";
            o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
        },
        cancelamento: ct);
}
