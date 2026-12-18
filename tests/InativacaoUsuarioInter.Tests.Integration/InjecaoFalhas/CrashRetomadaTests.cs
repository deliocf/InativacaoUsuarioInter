using System.Diagnostics;
using InativacaoUsuarioInter.Service.Ciclo;
using InativacaoUsuarioInter.Service.Resiliencia;
using InativacaoUsuarioInter.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace InativacaoUsuarioInter.Tests.Integration.InjecaoFalhas;

/// <summary>
/// T061 + feature 003 T040 — crash no meio do arquivo e retomada (CA-08, FR-021, análises C2/H1): em processo, para cada
/// ponto (incluindo a queda depois do 201 da APICondominio), e com processo real encerrado por
/// <see cref="Environment.FailFast(string)"/>. O Inter entrega pela APICondominio real.
/// </summary>
public sealed class CrashRetomadaTests(SqlServerFixture sql)
{
    // 1º registro já inativo antes do processamento; 2º e 3º ativos.
    private const string Conteudo = "11111111111,1,Ana\r\n22222222222,2,Maria\r\n33333333333,3,Carlos\r\n";

    private static async Task SemearAsync(BancoTeste banco, CancellationToken ct)
    {
        await banco.InserirUsuarioAsync("11111111111", 1, cancelamento: ct);
        await banco.InserirUsuarioAsync("22222222222", 0, cancelamento: ct);
        await banco.InserirUsuarioAsync("33333333333", 0, cancelamento: ct);
    }

    private static async Task VerificarAsync(AmbienteTeste ambiente, BancoTeste banco, ApiCondominioFixture api, CancellationToken ct)
    {
        // Feature 002 (FR-014/FR-015): inclusive o já inativo (11111111111) recebe a marca de download.
        foreach (var cpf in new[] { "11111111111", "22222222222", "33333333333" })
        {
            Assert.Equal([((short)1, (bool?)true)], await banco.ObterEstadosDownloadAsync(cpf, ct));
        }

        var auditoria = ambiente.LinhasLog("Logs");
        Assert.Equal(3, auditoria.Length);
        Assert.EndsWith("status=JA_INATIVO", Assert.Single(auditoria, l => l.Contains("cpf=11111111111", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.EndsWith("status=INATIVADO", Assert.Single(auditoria, l => l.Contains("cpf=22222222222", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.EndsWith("status=INATIVADO", Assert.Single(auditoria, l => l.Contains("cpf=33333333333", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.Empty(ambiente.LinhasLog("Fail"));
        // Feature 002 (FR-006/FR-008) + 003: histórico em Processed, entregue pela APICondominio e fila Output vazia.
        Assert.Equal(["20261111103000.txt"], ambiente.Arquivos("Processed"));
        Assert.Equal(Conteudo, await File.ReadAllTextAsync(ambiente.Pasta("Processed", "20261111103000.txt"), ct));
        Assert.Empty(ambiente.Arquivos("Output"));
        Assert.Equal(["20261111103000.txt"], api.ArquivosEntrada());
        Assert.Equal(Conteudo, await File.ReadAllTextAsync(Path.Combine(api.InputFolder, "20261111103000.txt"), ct));
        Assert.False(Directory.Exists(ambiente.PastaCondominio("Input")));
        Assert.Empty(ambiente.Arquivos("Input"));
        // 2 inativações + a marca de download do já inativo (feature 002, FR-015), cada uma exatamente uma vez.
        Assert.Equal(3, await banco.ContarHistoricoAsync(ct));
    }

    [Theory]
    [InlineData(PontoFalha.AposIntencao, 1)]
    [InlineData(PontoFalha.AposIntencao, 2)]
    [InlineData(PontoFalha.AposComandoWAccess, 1)]
    [InlineData(PontoFalha.AposComandoWAccess, 2)]
    [InlineData(PontoFalha.AposRegistrarResultado, 2)]
    [InlineData(PontoFalha.AposAppendLog, 1)]
    [InlineData(PontoFalha.AposAppendLog, 3)]
    [InlineData(PontoFalha.AposGravarPartes, 1)]
    [InlineData(PontoFalha.AntesRemoverOriginal, 1)]
    [InlineData(PontoFalha.AposEnvioApi, 1)]
    [InlineData(PontoFalha.AposRegistrarEntregue, 1)]
    public async Task Crash_em_processo_e_retomada_sem_perda_nem_duplicacao(PontoFalha ponto, int ocorrencia)
    {
        var ct = TestContext.Current.CancellationToken;
        var gatilho = new PontoFalhaEmProcesso(ponto, ocorrencia);
        await using var cenario = await Cenario.CriarAsync(
            sql, ajustarServicos: s => s.AddSingleton<IPontoFalha>(gatilho), cancelamento: ct, comApi: true);
        await SemearAsync(cenario.Banco, ct);
        cenario.Ambiente.Depositar("20261111103000.txt", Conteudo);

        await Assert.ThrowsAsync<InterrupcaoSimuladaException>(() => cenario.CicloAsync(ct));
        Assert.True(gatilho.Disparado);

        await cenario.ReiniciarAsync(s => s.AddSingleton<IPontoFalha>(new PontoFalhaNulo()));
        await cenario.CicloAsync(ct);
        await cenario.CicloAsync(ct);

        await VerificarAsync(cenario.Ambiente, cenario.Banco, cenario.ApiObrigatoria, ct);
        if (ponto == PontoFalha.AposEnvioApi)
        {
            // Queda depois do 201 e antes de registrar Entregue: o reenvio recebe 200, sem segundo arquivo.
            Assert.Equal(
                ["resultado=CRIADO", "resultado=IDENTICO"],
                cenario.ApiObrigatoria.LerAuditoria().Select(l => l[(l.LastIndexOf('|') + 2)..]));
        }
    }

    [Theory]
    [InlineData(PontoFalha.AposComandoWAccess)]
    [InlineData(PontoFalha.AposRegistrarResultado)]
    [InlineData(PontoFalha.AposGravarPartes)]
    public async Task Crash_de_processo_real_com_FailFast_e_retomada(PontoFalha ponto)
    {
        var ct = TestContext.Current.CancellationToken;
        var banco = await sql.CriarBancoAsync(ct);
        await SemearAsync(banco, ct);
        using var ambiente = AmbienteTeste.Criar(banco.StringConexao);
        await using var api = await ApiCondominioFixture.IniciarAsync(cancelamento: ct);
        ambiente.UsarApi(api);
        ambiente.Depositar("20261111103000.txt", Conteudo);

        using (var primeiro = Iniciar(ambiente, ponto))
        {
            using var garantia = new EncerrarAoSair(primeiro);
            Assert.True(await ProcessoServico.AguardarSaidaAsync(primeiro, TimeSpan.FromSeconds(90), ct), "O processo não terminou no ponto de falha.");
            Assert.NotEqual(0, primeiro.ExitCode);
        }

        using (var segundo = Iniciar(ambiente, null))
        {
            using var garantia = new EncerrarAoSair(segundo);
            var prazo = Stopwatch.StartNew();
            while (prazo.Elapsed < TimeSpan.FromSeconds(90)
                   && !(ambiente.Arquivos("Input").Length == 0 && ambiente.LinhasLog("Logs").Length == 3
                        && ambiente.Arquivos("Output").Length == 0 && api.ArquivosEntrada().Length > 0))
            {
                await Task.Delay(500, ct);
            }

            segundo.Kill(entireProcessTree: true);
            await segundo.WaitForExitAsync(ct);
        }

        await VerificarAsync(ambiente, banco, api, ct);
    }

    private static Process Iniciar(AmbienteTeste ambiente, PontoFalha? ponto) =>
        ProcessoServico.Iniciar(
            ambiente,
            ponto is { } p ? new Dictionary<string, string?> { [PontoFalhaProcesso.Variavel] = p.ToString() } : null);
}
