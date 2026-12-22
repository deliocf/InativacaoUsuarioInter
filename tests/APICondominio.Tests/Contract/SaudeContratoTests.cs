using System.Net;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.Contract;

/// <summary>T023 — contrato de <c>GET /saude</c> (contracts/api-arquivos.md, "Saúde"): anônimo e sem detalhes.</summary>
public sealed class SaudeContratoTests
{
    [Fact]
    public async Task Saude_responde_ok_anonimo_quando_destino_e_auditoria_estao_acessiveis()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();

        using var resposta = await cliente.GetAsync("/saude", ct);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("application/json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("""{"status":"ok"}""", await resposta.Content.ReadAsStringAsync(ct));
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task T084_saude_anonima_nao_grava_no_destino_nem_consulta_a_base()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        var criados = 0;
        using var observador = new FileSystemWatcher(api.InputFolder) { IncludeSubdirectories = true, EnableRaisingEvents = true };
        observador.Created += (_, _) => Interlocked.Increment(ref criados);
        var comandosAntes = ComandosBanco(api);

        for (var i = 0; i < 3; i++)
        {
            using var resposta = await cliente.GetAsync("/saude", ct);
            Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        }

        await Task.Delay(300, ct);
        Assert.Equal(0, Volatile.Read(ref criados));
        Assert.Equal(comandosAntes, ComandosBanco(api));
    }

    [Fact]
    public async Task T118_destino_travado_responde_503_no_timeout_e_so_uma_verificacao_fica_presa()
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
        var cronometro = System.Diagnostics.Stopwatch.StartNew();

        var respostas = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => cliente.GetAsync("/saude", ct)));

        cronometro.Stop();
        foreach (var resposta in respostas)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
            Assert.Equal("""{"status":"indisponivel"}""", await resposta.Content.ReadAsStringAsync(ct));
            resposta.Dispose();
        }

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
        Assert.Equal(1, ponto.Travadas);

        // Destino de volta: a verificação presa termina e as próximas respondem 200.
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

    private static int ComandosBanco(FabricaApi api) =>
        api.Logs.Entradas.Count(e => e.Contains("Executed DbCommand", StringComparison.Ordinal));

    [Fact]
    public async Task Saude_responde_503_sem_detalhes_quando_o_destino_some()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        Directory.Delete(api.InputFolder, recursive: true);

        using var resposta = await cliente.GetAsync("/saude", ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
        Assert.Equal("""{"status":"indisponivel"}""", await resposta.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task Saude_responde_503_quando_o_diretorio_da_auditoria_some()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        Directory.Delete(Path.Combine(api.DiretorioDados, "Logs"), recursive: true);

        using var resposta = await cliente.GetAsync("/saude", ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
    }
}
