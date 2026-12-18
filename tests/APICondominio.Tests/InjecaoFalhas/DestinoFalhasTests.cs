using System.Net;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using APICondominio.Recebimento;
using APICondominio.Resiliencia;
using APICondominio.Tests.Comum;
using APICondominio.Tests.Contract;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using Polly.CircuitBreaker;

namespace APICondominio.Tests.InjecaoFalhas;

/// <summary>T028 — falhas do destino e da auditoria (FR-007, FR-032, Princípios II e III).</summary>
public sealed class DestinoFalhasTests
{
    private const string Dados = "12345678901;1;Maria Eduarda";

    [Fact]
    public async Task Destino_sem_permissao_de_escrita_responde_503_sem_nada_parcial()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("A ACL de negação só existe no Windows (servidor de produção).");
            return;
        }

        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        var restaurar = NegarEscrita(api.InputFolder);
        try
        {
            using var resposta = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);

            await ApiArquivosContratoTests.AssertRespostaAsync(
                resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "DESTINO_INDISPONIVEL", ct);
            Assert.Empty(Directory.GetFiles(api.InputFolder));
        }
        finally
        {
            restaurar();
        }
    }

    [Fact]
    public async Task Destino_removido_durante_a_execucao_responde_503()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        Directory.Delete(api.InputFolder, recursive: true);

        using var resposta = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);

        await ApiArquivosContratoTests.AssertRespostaAsync(
            resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "DESTINO_INDISPONIVEL", ct);
        Assert.False(Directory.Exists(api.InputFolder));
    }

    [Fact]
    public async Task Arquivo_final_bloqueado_tenta_de_novo_e_responde_503()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(o => o.Configuracao["Resiliencia:Destino:Circuito:MinimoChamadas"] = "100", cancelamento: ct);
        var caminho = Path.Combine(api.InputFolder, "bloqueado.txt");
        await File.WriteAllTextAsync(caminho, Dados, ct);

        using (new FileStream(caminho, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var resposta = await api.EnviarAsync("bloqueado.txt", Dados, api.Token, cancelamento: ct);

            await ApiArquivosContratoTests.AssertRespostaAsync(
                resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "DESTINO_INDISPONIVEL", ct);
        }

        api.ColetarTelemetria();
        Assert.Equal(3, Soma(api, "retentativas"));
        Assert.Equal(Dados, await File.ReadAllTextAsync(caminho, ct));
    }

    [Fact]
    public async Task Queda_entre_temporario_e_Move_deixa_so_o_temporario_que_a_limpeza_remove()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.RelogioSimulado = true;
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        ponto.SimularQueda();

        using var resposta = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.InternalServerError, resposta.StatusCode);
        Assert.False(File.Exists(Path.Combine(api.InputFolder, "a.txt")));
        Assert.Single(Directory.GetFiles(api.InputFolder, "*" + GravadorDestino.SufixoTemporario));

        var limite = DateTime.UtcNow.AddSeconds(20);
        while (Directory.GetFiles(api.InputFolder).Length > 0 && DateTime.UtcNow < limite)
        {
            api.Relogio!.Advance(TimeSpan.FromMinutes(61));
            await Task.Delay(100, ct);
        }

        Assert.Empty(Directory.GetFiles(api.InputFolder));
    }

    [Fact]
    public async Task Circuito_aberto_responde_503_imediato()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Resiliencia:Destino:Circuito:MinimoChamadas"] = "2";
                o.Configuracao["Resiliencia:Destino:Circuito:PausaSegundos"] = "600";
            },
            cancelamento: ct);
        Directory.Delete(api.InputFolder, recursive: true);
        for (var i = 0; i < 2; i++)
        {
            (await api.EnviarAsync($"f{i}.txt", Dados, api.Token, cancelamento: ct)).Dispose();
        }

        Assert.Equal(CircuitState.Open, api.Obter<PipelineDestino>().EstadoCircuito);
        Directory.CreateDirectory(api.InputFolder);

        using var resposta = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);

        await ApiArquivosContratoTests.AssertRespostaAsync(
            resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "DESTINO_INDISPONIVEL", ct);
        Assert.Empty(Directory.GetFiles(api.InputFolder));
    }

    [Fact]
    public async Task Auditoria_sem_permissao_responde_500_e_o_reenvio_recebe_200_IDENTICO()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("A ACL de negação só existe no Windows (servidor de produção).");
            return;
        }

        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        var restaurar = NegarEscrita(Path.GetDirectoryName(api.CaminhoAuditoria)!);
        try
        {
            using var resposta = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);

            await ApiArquivosContratoTests.AssertRespostaAsync(
                resposta, HttpStatusCode.InternalServerError, "FALHA", "AUDITORIA_INDISPONIVEL", ct);
        }
        finally
        {
            restaurar();
        }

        using var reenvio = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.OK, reenvio.StatusCode);
        Assert.EndsWith("resultado=IDENTICO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    private static long Soma(FabricaApi api, string nome)
    {
        long total = 0;
        foreach (var metrica in api.Metricas.Copia().Where(m => m.Name == nome))
        {
            foreach (ref readonly var ponto in metrica.GetMetricPoints())
            {
                total += ponto.GetSumLong();
            }
        }

        return total;
    }

    [SupportedOSPlatform("windows")]
    private static Action NegarEscrita(string pasta)
    {
        var diretorio = new DirectoryInfo(pasta);
        var regra = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!,
            FileSystemRights.CreateFiles | FileSystemRights.AppendData | FileSystemRights.WriteData,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Deny);
        var seguranca = diretorio.GetAccessControl();
        seguranca.AddAccessRule(regra);
        diretorio.SetAccessControl(seguranca);
        return () =>
        {
            var atual = diretorio.GetAccessControl();
            atual.RemoveAccessRule(regra);
            diretorio.SetAccessControl(atual);
        };
    }
}
