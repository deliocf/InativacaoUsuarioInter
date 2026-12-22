using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.Integration;

/// <summary>T118 — limpeza periódica de temporários: arquivo bloqueado e destino parado (Princípios II e IV).</summary>
public sealed class LimpezaTemporariosTests
{
    [Fact]
    public async Task Temporario_bloqueado_nao_impede_a_remocao_dos_demais()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("O bloqueio de exclusão por arquivo aberto só existe no Windows (servidor de produção).");
            return;
        }

        var ct = TestContext.Current.CancellationToken;
        var entrada = Directory.CreateTempSubdirectory("apicondominio-limpeza-").FullName;
        var antigos = new[] { "a", "b", "c" }.Select(n => Path.Combine(entrada, n + GravadorDestino.SufixoTemporario)).ToArray();
        foreach (var antigo in antigos)
        {
            await File.WriteAllTextAsync(antigo, "x", ct);
            File.SetLastWriteTimeUtc(antigo, DateTime.UtcNow.AddHours(-3));
        }

        try
        {
            using (new FileStream(antigos[0], FileMode.Open, FileAccess.Read, FileShare.None))
            {
                // A limpeza roda na partida.
                await using var api = await FabricaApi.IniciarAsync(inputFolder: entrada, cancelamento: ct);
                var span = await EsperarSpanAsync(api, ct);

                Assert.Equal([Path.GetFileName(antigos[0])], api.ArquivosEntrada());
                Assert.Equal("transitoria", span.GetTagItem("resultado"));
                Assert.Equal(2, Convert.ToInt32(span.GetTagItem("arquivos_removidos"), System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            Directory.Delete(entrada, recursive: true);
        }
    }

    [Fact]
    public async Task Destino_parado_encerra_a_limpeza_no_timeout()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        ponto.Travar(PontoFalhaApi.ConsultaDestino);
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Resiliencia:Destino:TimeoutOperacaoSegundos"] = "1";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);

        var span = await EsperarSpanAsync(api, ct);

        Assert.Equal("transitoria", span.GetTagItem("resultado"));
        Assert.InRange(span.Duration, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
    }

    private static async Task<System.Diagnostics.Activity> EsperarSpanAsync(FabricaApi api, CancellationToken ct)
    {
        var limite = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < limite)
        {
            api.ColetarTelemetria();
            if (api.Spans.Copia().FirstOrDefault(s => s.DisplayName == "manutencao.limpar_temporarios") is { } span)
            {
                return span;
            }

            await Task.Delay(50, ct);
        }

        throw new Xunit.Sdk.XunitException("Span manutencao.limpar_temporarios não emitido.");
    }
}
