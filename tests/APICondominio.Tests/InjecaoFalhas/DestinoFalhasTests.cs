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

        // T108: auditoria, classificação (permissão negada não é transitória: sem retentativa) e telemetria.
        Assert.EndsWith("| arquivo=a.txt | sha256=" + Sha256(Dados) + " | resultado=INDISPONIVEL", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        AssertClassificacao(api, "a.txt", "transitoria", "DESTINO_INDISPONIVEL", tentativas: 1);
        Assert.Equal(0, Soma(api, "retentativas"));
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

        // T108: auditoria, classificação e telemetria.
        Assert.EndsWith("| arquivo=a.txt | sha256=" + Sha256(Dados) + " | resultado=INDISPONIVEL", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        AssertClassificacao(api, "a.txt", "transitoria", "DESTINO_INDISPONIVEL", tentativas: 1);
        Assert.Equal(0, Soma(api, "retentativas"));
    }

    [Fact]
    public async Task T096_latencia_acima_do_timeout_responde_503_dentro_do_orcamento_sem_nada_visivel()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado { Latencia = TimeSpan.FromSeconds(30) };
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Resiliencia:Destino:TimeoutOperacaoSegundos"] = "1";
                o.Configuracao["Resiliencia:Destino:MaxTentativas"] = "1";
                o.Configuracao["Resiliencia:Destino:Circuito:MinimoChamadas"] = "100";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        var cronometro = System.Diagnostics.Stopwatch.StartNew();

        using var resposta = await api.EnviarAsync("lento.txt", Dados, api.Token, cancelamento: ct);

        cronometro.Stop();
        await ApiArquivosContratoTests.AssertRespostaAsync(
            resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "DESTINO_INDISPONIVEL", ct);

        // 2 tentativas de 1 s mais o atraso do retry: bem abaixo dos 30 s de latência injetada.
        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10));
        Assert.DoesNotContain(api.ArquivosEntrada(), a => !a.EndsWith(GravadorDestino.SufixoTemporario, StringComparison.Ordinal));
        await EsperarDestinoVazioAsync(api, ct);
        Assert.EndsWith("resultado=INDISPONIVEL", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        api.ColetarTelemetria();
        Assert.Equal(1, Soma(api, "retentativas"));
        var gravacao = Assert.Single(api.Spans.Copia(), s => s.DisplayName == "destino.gravar");
        Assert.Equal("transitoria", gravacao.GetTagItem("resultado"));
        Assert.Equal(2, Convert.ToInt32(gravacao.GetTagItem("tentativa"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("DESTINO_INDISPONIVEL", gravacao.GetTagItem("status_detalhado"));
    }

    [Fact]
    public async Task T110_passo_sincrono_travado_respeita_o_timeout_e_nada_aparece_depois_do_503()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Resiliencia:Destino:TimeoutOperacaoSegundos"] = "1";
                o.Configuracao["Resiliencia:Destino:MaxTentativas"] = "0";
                o.Configuracao["Resiliencia:Destino:Circuito:MinimoChamadas"] = "100";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        ponto.Segurar();
        var cronometro = System.Diagnostics.Stopwatch.StartNew();

        // O passo síncrono entre o temporário e o Move fica travado (compartilhamento parado); o timeout limita a resposta.
        using (var resposta = await api.EnviarAsync("travado.txt", Dados, api.Token, cancelamento: ct))
        {
            cronometro.Stop();
            await ApiArquivosContratoTests.AssertRespostaAsync(
                resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "DESTINO_INDISPONIVEL", ct);
        }

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
        Assert.EndsWith("resultado=INDISPONIVEL", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);

        // Destravado depois do 503: o trabalho abandonado não publica o nome final e apaga o próprio temporário.
        ponto.Liberar();
        await EsperarDestinoVazioAsync(api, ct);

        // O reenvio do Inter grava normalmente.
        using var reenvio = await api.EnviarAsync("travado.txt", Dados, api.Token, cancelamento: ct);
        Assert.Equal(HttpStatusCode.Created, reenvio.StatusCode);
        Assert.Equal(["travado.txt"], api.ArquivosEntrada());
    }

    [Fact]
    public async Task T117_limpeza_travada_depois_do_timeout_nao_segura_a_resposta()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado { Latencia = TimeSpan.FromSeconds(30) };
        await using var api = await FabricaApi.IniciarAsync(
            o =>
            {
                o.Configuracao["Resiliencia:Destino:TimeoutOperacaoSegundos"] = "1";
                o.Configuracao["Resiliencia:Destino:MaxTentativas"] = "0";
                o.Configuracao["Resiliencia:Destino:Circuito:MinimoChamadas"] = "100";
                o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto);
            },
            cancelamento: ct);
        ponto.Travar(PontoFalhaApi.AntesLimpeza);
        var cronometro = System.Diagnostics.Stopwatch.StartNew();

        // Escrita acima do timeout e, depois, a limpeza do temporário também parada.
        using (var resposta = await api.EnviarAsync("parado.txt", Dados, api.Token, cancelamento: ct))
        {
            cronometro.Stop();
            await ApiArquivosContratoTests.AssertRespostaAsync(
                resposta, HttpStatusCode.ServiceUnavailable, "INDISPONIVEL", "DESTINO_INDISPONIVEL", ct);
        }

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(10));
        Assert.False(File.Exists(Path.Combine(api.InputFolder, "parado.txt")));
        Assert.EndsWith(
            "| arquivo=parado.txt | sha256=" + Sha256(Dados) + " | resultado=INDISPONIVEL", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        AssertClassificacao(api, "parado.txt", "transitoria", "DESTINO_INDISPONIVEL", tentativas: 1);

        // Destravada, a limpeza termina em segundo plano; o reenvio grava uma única vez.
        ponto.Destravar();
        ponto.Latencia = TimeSpan.Zero;
        await EsperarDestinoVazioAsync(api, ct);
        using var reenvio = await api.EnviarAsync("parado.txt", Dados, api.Token, cancelamento: ct);
        Assert.Equal(HttpStatusCode.Created, reenvio.StatusCode);
        Assert.Equal(["parado.txt"], api.ArquivosEntrada());
    }

    /// <summary>Depois de um timeout o temporário é apagado em segundo plano (T117): espera a pasta ficar vazia.</summary>
    private static async Task EsperarDestinoVazioAsync(FabricaApi api, CancellationToken ct)
    {
        var limite = DateTime.UtcNow.AddSeconds(10);
        while (Directory.GetFiles(api.InputFolder).Length > 0 && DateTime.UtcNow < limite)
        {
            await Task.Delay(50, ct);
        }

        Assert.Empty(Directory.GetFiles(api.InputFolder));
    }

    [Fact]
    public async Task T096_bloqueio_intermitente_eh_transitorio_e_a_retentativa_grava_201()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        await using var api = await FabricaApi.IniciarAsync(o => o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto), cancelamento: ct);
        ponto.SimularBloqueioTransitorio(vezes: 1);

        using var resposta = await api.EnviarAsync("intermitente.txt", Dados, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.Created, resposta.StatusCode);
        Assert.Equal(["intermitente.txt"], api.ArquivosEntrada());
        Assert.Equal(Dados, await File.ReadAllTextAsync(Path.Combine(api.InputFolder, "intermitente.txt"), ct));
        Assert.Empty(Directory.GetFiles(api.InputFolder, "*" + GravadorDestino.SufixoTemporario));
        Assert.EndsWith("resultado=CRIADO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        api.ColetarTelemetria();
        Assert.Equal(1, Soma(api, "retentativas"));
        var gravacao = Assert.Single(api.Spans.Copia(), s => s.DisplayName == "destino.gravar");
        Assert.Equal("sucesso", gravacao.GetTagItem("resultado"));
        Assert.Equal(2, Convert.ToInt32(gravacao.GetTagItem("tentativa"), System.Globalization.CultureInfo.InvariantCulture));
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
        Assert.EndsWith("resultado=INDISPONIVEL", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        AssertClassificacao(api, "bloqueado.txt", "transitoria", "DESTINO_INDISPONIVEL", tentativas: 4);
    }

    [Fact]
    public async Task Queda_entre_temporario_e_Move_e_retomada_pelo_reenvio_sem_perda_nem_duplicata()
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

        // T108: a tentativa interrompida fica na auditoria e na telemetria, classificada como falha transitória.
        Assert.EndsWith("| arquivo=a.txt | sha256=- | resultado=FALHA", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        AssertClassificacao(api, "a.txt", "transitoria", "ERRO_INTERNO", tentativas: 1);

        // Retomada: o reenvio do Inter grava o arquivo uma única vez (nenhuma perda, nenhum efeito duplicado).
        using var reenvio = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);
        Assert.Equal(HttpStatusCode.Created, reenvio.StatusCode);
        Assert.Equal(Dados, await File.ReadAllTextAsync(Path.Combine(api.InputFolder, "a.txt"), ct));
        Assert.Equal(["a.txt"], api.ArquivosEntrada().Where(a => !a.EndsWith(GravadorDestino.SufixoTemporario, StringComparison.Ordinal)));
        Assert.EndsWith("resultado=CRIADO", api.LerAuditoria()[^1], StringComparison.Ordinal);

        // O temporário da queda é removido pela limpeza; o arquivo final fica.
        var limite = DateTime.UtcNow.AddSeconds(20);
        while (Directory.GetFiles(api.InputFolder, "*" + GravadorDestino.SufixoTemporario).Length > 0 && DateTime.UtcNow < limite)
        {
            api.Relogio!.Advance(TimeSpan.FromMinutes(61));
            await Task.Delay(100, ct);
        }

        Assert.Equal(["a.txt"], api.ArquivosEntrada());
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

        // T108: as três tentativas auditadas; com o circuito aberto, nenhuma execução chega ao destino; o gauge mostra Aberto.
        Assert.Equal(3, api.LerAuditoria().Count(l => l.EndsWith("resultado=INDISPONIVEL", StringComparison.Ordinal)));
        AssertClassificacao(api, "a.txt", "transitoria", "DESTINO_INDISPONIVEL", tentativas: 0);
        Assert.Equal(1, EstadoCircuito(api));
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

        // T108: o destino gravou (sucesso no span da gravação); a recusa por falta de auditoria é transitória.
        Assert.Empty(api.LerAuditoria());
        var gravacao = AssertClassificacao(api, "a.txt", "transitoria", "AUDITORIA_INDISPONIVEL", tentativas: null);
        Assert.Equal("sucesso", gravacao.GetTagItem("resultado"));

        using var reenvio = await api.EnviarAsync("a.txt", Dados, api.Token, cancelamento: ct);

        Assert.Equal(HttpStatusCode.OK, reenvio.StatusCode);
        Assert.EndsWith("resultado=IDENTICO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    /// <summary>
    /// Classificação do erro na telemetria (Princípio V): span raiz com <paramref name="classe"/> e
    /// <paramref name="status"/>; devolve o span <c>destino.gravar</c> filho (com o número de tentativas, se informado).
    /// </summary>
    private static System.Diagnostics.Activity AssertClassificacao(FabricaApi api, string arquivo, string classe, string status, int? tentativas)
    {
        api.ColetarTelemetria();
        var raiz = api.Spans.Copia().Last(s => s.DisplayName == "recebimento.integracao" && (string?)s.GetTagItem("arquivo") == arquivo);
        Assert.Equal(classe, raiz.GetTagItem("resultado"));
        Assert.Equal(status, raiz.GetTagItem("status_detalhado"));
        Assert.True(MetricasTeste.Tem(api, "recebimentos", "integracao", Assert.IsType<string>(Resultado(status))));
        var gravacao = Assert.Single(api.Spans.Copia(), s => s.DisplayName == "destino.gravar" && s.ParentSpanId == raiz.SpanId);
        if (tentativas is { } esperado)
        {
            Assert.Equal(esperado, Convert.ToInt32(gravacao.GetTagItem("tentativa"), System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(classe, gravacao.GetTagItem("resultado"));
        }

        return gravacao;
    }

    private static string Resultado(string status) => status switch
    {
        "DESTINO_INDISPONIVEL" => "INDISPONIVEL",
        _ => "FALHA",
    };

    private static string Sha256(string texto) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(texto)));

    private static long EstadoCircuito(FabricaApi api)
    {
        foreach (var metrica in api.Metricas.Copia().Where(m => m.Name == "circuito_estado"))
        {
            foreach (ref readonly var ponto in metrica.GetMetricPoints())
            {
                foreach (var tag in ponto.Tags)
                {
                    if (tag.Key == "dependencia" && Equals(tag.Value, PipelineDestino.Nome))
                    {
                        return ponto.GetGaugeLastValueLong();
                    }
                }
            }
        }

        return -1;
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
