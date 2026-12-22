using System.Diagnostics;
using System.Net;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using APICondominio.Tests.Contract;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.InjecaoFalhas;

/// <summary>T129 — disco da auditoria parado (FR-032, Princípios II, III e VI): respostas no prazo e linhas íntegras.</summary>
public sealed class AuditoriaParadaTests
{
    private const string Dados = "12345678901;1;Maria Eduarda";

    [Fact]
    public async Task T129_auditoria_parada_aceite_vira_500_recusa_segue_igual_e_o_reenvio_recebe_200()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Armazenamento:TimeoutAuditoriaSegundos"] = "1";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        ponto.Travar(PontoFalhaApi.GravacaoAuditoria);
        var cronometro = Stopwatch.StartNew();

        var aceite = api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);
        var recusas = Enumerable.Range(0, 4).Select(_ => api.EnviarAsync("b.exe", Dados, api.Token, cancelamento: ct)).ToArray();

        using (var resposta = await aceite)
        {
            await ApiArquivosContratoTests.AssertRespostaAsync(
                resposta, HttpStatusCode.InternalServerError, "FALHA", "AUDITORIA_INDISPONIVEL", ct);
        }

        foreach (var recusa in recusas)
        {
            using var resposta = await recusa;
            Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        }

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
        Assert.Equal(1, ponto.Travadas);
        Assert.Empty(api.LerAuditoria());
        Assert.Contains(api.Logs.Entradas, e => e.Contains("Auditoria de recusa não gravada (AuditoriaIndisponivelException)", StringComparison.Ordinal));
        api.ColetarTelemetria();
        var raiz = Assert.Single(
            api.Spans.Copia(), s => s.DisplayName == "recebimento.integracao" && (string?)s.GetTagItem("arquivo") == "a.txt");
        Assert.Equal("transitoria", raiz.GetTagItem("resultado"));
        Assert.Equal("AUDITORIA_INDISPONIVEL", raiz.GetTagItem("status_detalhado"));

        // Disco de volta: o arquivo já está no destino, e o reenvio do Inter confirma o recebimento uma única vez.
        ponto.Destravar();
        using var reenvio = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);
        Assert.Equal(HttpStatusCode.OK, reenvio.StatusCode);
        Assert.Equal(["a.txt"], api.ArquivosEntrada());
        var linhas = api.LerAuditoria();

        // A linha que estava em gravação e a do reenvio, inteiras; as que desistiram na fila ficaram só no log técnico.
        Assert.Equal(2, linhas.Length);
        Assert.All(linhas, l => Assert.Matches(ContratoAuditoria.Linha, l));
        Assert.EndsWith("resultado=IDENTICO", linhas[^1], StringComparison.Ordinal);
    }
}
