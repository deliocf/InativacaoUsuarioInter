using System.Net;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.Integration;

/// <summary>T066 — <c>/saude/detalhe</c> autenticado e <c>GET /saude</c> conferindo também a base de usuários.</summary>
public sealed class SaudeDetalheTests
{
    [Fact]
    public async Task Detalhe_mostra_destino_base_auditoria_e_circuito()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();

        using var resposta = await navegador.GetAsync("/saude/detalhe");
        var html = await NavegadorTeste.HtmlAsync(resposta);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains("Pasta de destino (InputFolder)</th><td>Disponível", html, StringComparison.Ordinal);
        Assert.Contains("Base de usuários</th><td>Disponível", html, StringComparison.Ordinal);
        Assert.Contains("Auditoria (log_recebimento.log)</th><td>Disponível", html, StringComparison.Ordinal);
        Assert.Contains("Circuito do destino</th><td>Fechado", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T118_detalhe_com_destino_travado_responde_no_timeout_como_indisponivel()
    {
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Saude:TimeoutSegundos"] = "1";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();
        ponto.Travar(PontoFalhaApi.ConsultaDestino);
        var cronometro = System.Diagnostics.Stopwatch.StartNew();

        using var resposta = await navegador.GetAsync("/saude/detalhe");

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
        var html = await NavegadorTeste.HtmlAsync(resposta);
        Assert.Contains("Pasta de destino (InputFolder)</th><td>Indisponível", html, StringComparison.Ordinal);
        Assert.Contains("Auditoria (log_recebimento.log)</th><td>Disponível", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saude_anonima_fica_indisponivel_sem_a_base_de_usuarios()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var cliente = api.CriarCliente();
        using (var antes = await cliente.GetAsync(new Uri("/saude", UriKind.Relative), TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, antes.StatusCode);
        }

        File.Delete(Path.Combine(api.DiretorioDados, "database.db"));

        using var depois = await cliente.GetAsync(new Uri("/saude", UriKind.Relative), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, depois.StatusCode);
        Assert.Equal("""{"status":"indisponivel"}""", await depois.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(api.DiretorioDados, "database.db")));
    }
}
