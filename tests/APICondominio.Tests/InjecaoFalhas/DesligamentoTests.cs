using System.Diagnostics;
using System.Net;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.InjecaoFalhas;

/// <summary>T132 — parada da aplicação com um recebimento em andamento (constituição, "Shutdown gracioso"; Princípio III).</summary>
public sealed class DesligamentoTests
{
    private const string Dados = "12345678901;1;Maria Eduarda";

    [Fact]
    public async Task T132_envio_em_andamento_conclui_dentro_do_prazo_de_desligamento()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(o => o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto), cancelamento: ct);
        ponto.Segurar();
        var envio = api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);
        Assert.True(await ponto.EsperarChegadaAsync(TimeSpan.FromSeconds(20)));

        var parada = api.PararAsync();
        await Task.Delay(1000, ct);
        Assert.False(parada.IsCompleted);
        ponto.Liberar();

        using var resposta = await envio;
        await parada;
        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal(["a.txt"], api.ArquivosEntrada());
        Assert.EndsWith("resultado=CRIADO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T132_envio_que_passa_do_prazo_eh_abandonado_sem_arquivo_e_o_reenvio_eh_aceito()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado { Latencia = TimeSpan.FromSeconds(30) };
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                // Destino parado: 11 tentativas de 1 s, bem mais que os 3 s de desligamento.
                o.Configuracao["Desligamento:TimeoutSegundos"] = "3";
                o.Configuracao["Recebimento:TimeoutRecepcaoSegundos"] = "1";
                o.Configuracao["Armazenamento:TimeoutAuditoriaSegundos"] = "1";
                o.Configuracao["Resiliencia:Destino:TimeoutOperacaoSegundos"] = "1";
                o.Configuracao["Resiliencia:Destino:MaxTentativas"] = "10";
                o.Configuracao["Resiliencia:Destino:Circuito:MinimoChamadas"] = "100";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        var concorrencia = api.Obter<LimitadorConcorrencia>();
        var envio = api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);
        while (concorrencia.EmExecucao == 0)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(20, ct);
        }

        var cronometro = Stopwatch.StartNew();
        await api.PararAsync();

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(2.5), TimeSpan.FromSeconds(8));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => envio);
        Assert.DoesNotContain("a.txt", api.ArquivosEntrada());

        // Nova partida, destino de volta: o reenvio do cliente é aceito.
        ponto.Latencia = TimeSpan.Zero;
        await api.IniciarAsync(ct);
        using var reenvio = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);
        Assert.Contains(reenvio.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.OK });
        Assert.Equal(Dados, await File.ReadAllTextAsync(Path.Combine(api.InputFolder, "a.txt"), ct));
    }
}
