using System.Diagnostics;
using System.Text;
using APICondominio.Auditoria;
using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using APICondominio.Tests.Contract;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace APICondominio.Tests.Unit;

/// <summary>T009 — escritor da auditoria (research R-09): formato, sanitização, acréscimo e concorrência.</summary>
public sealed class EscritorAuditoriaTests : IDisposable
{
    private readonly string _raiz = Path.Combine(Path.GetTempPath(), "apicondominio-testes", Guid.NewGuid().ToString("N")[..12]);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_raiz, recursive: true);
        }
        catch (IOException)
        {
            // Melhor esforço.
        }
    }

    [Fact]
    public void Formata_linha_com_fuso_segundos_e_CRLF()
    {
        var quando = new DateTimeOffset(2026, 12, 18, 10, 30, 0, 123, TimeSpan.FromHours(-3));
        var linha = LinhaAuditoria.Integracao("203.0.113.10", "movimento_001.txt", new string('a', 64), ResultadoRecebimento.Criado);

        var texto = EscritorAuditoria.Formatar(linha, quando);

        Assert.Equal(
            $"2026-12-18T10:30:00-03:00 | integracao | origem=203.0.113.10 | arquivo=movimento_001.txt | sha256={new string('a', 64)} | resultado=CRIADO\r\n",
            texto);
    }

    [Fact]
    public void Campos_ausentes_viram_hifen()
    {
        var texto = EscritorAuditoria.Formatar(
            LinhaAuditoria.Integracao(null, null, null, ResultadoRecebimento.NaoAutorizado), DateTimeOffset.UnixEpoch);

        Assert.EndsWith("| integracao | origem=- | arquivo=- | sha256=- | resultado=NAO_AUTORIZADO\r\n", texto, StringComparison.Ordinal);
    }

    [Fact]
    public void Upload_registra_o_usuario()
    {
        var texto = EscritorAuditoria.Formatar(
            LinhaAuditoria.Upload("Admin", "lista.json", null, ResultadoRecebimento.Conflito), DateTimeOffset.UnixEpoch);

        Assert.Contains(" | upload | usuario=Admin | arquivo=lista.json | sha256=- | resultado=CONFLITO\r\n", texto, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a|b.txt", "a_b.txt")]
    [InlineData("a\r\nb.txt", "a__b.txt")]
    [InlineData("a\tb\u0001.txt", "a_b_.txt")]
    [InlineData("", "-")]
    [InlineData(null, "-")]
    public void Sanitiza_controles_barra_vertical_e_quebras(string? valor, string esperado) =>
        Assert.Equal(esperado, EscritorAuditoria.Sanitizar(valor));

    [Fact]
    public void Sanitizacao_trunca_em_200_caracteres()
    {
        Assert.Equal(200, EscritorAuditoria.Sanitizar(new string('x', 500)).Length);
    }

    [Fact]
    public async Task Grava_em_UTF8_sem_BOM_somente_por_acrescimo_criando_o_diretorio()
    {
        var ct = TestContext.Current.CancellationToken;
        using var escritor = Criar();

        await escritor.RegistrarAsync(LinhaAuditoria.Integracao("1.1.1.1", "ação.txt", null, ResultadoRecebimento.Invalido), ct);
        await escritor.RegistrarAsync(LinhaAuditoria.Integracao("1.1.1.1", "b.txt", null, ResultadoRecebimento.Invalido), ct);

        var bytes = await File.ReadAllBytesAsync(escritor.Caminho, ct);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble), "sem BOM");
        var linhas = Encoding.UTF8.GetString(bytes).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, linhas.Length);
        Assert.Contains("arquivo=ação.txt", linhas[0], StringComparison.Ordinal);
        Assert.Contains("arquivo=b.txt", linhas[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cinquenta_gravacoes_concorrentes_nao_misturam_linhas()
    {
        var ct = TestContext.Current.CancellationToken;
        using var escritor = Criar();

        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(
            () => escritor.RegistrarAsync(LinhaAuditoria.Integracao("10.0.0.1", $"arquivo_{i:D2}.txt", null, ResultadoRecebimento.Invalido), ct), ct)));

        var linhas = await File.ReadAllLinesAsync(escritor.Caminho, ct);
        Assert.Equal(50, linhas.Length);
        Assert.All(linhas, l => Assert.Matches(ContratoAuditoria.Linha, l));
        Assert.Equal(50, linhas.Select(l => l.Split(" | ")[3]).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task Arquivo_pode_ser_lido_durante_a_escrita()
    {
        var ct = TestContext.Current.CancellationToken;
        using var escritor = Criar();
        await escritor.RegistrarAsync(LinhaAuditoria.Integracao("1.1.1.1", "a.txt", null, ResultadoRecebimento.Invalido), ct);

        using var leitor = new FileStream(escritor.Caminho, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        await escritor.RegistrarAsync(LinhaAuditoria.Integracao("1.1.1.1", "b.txt", null, ResultadoRecebimento.Invalido), ct);
        using var texto = new StreamReader(leitor);

        Assert.Equal(2, (await texto.ReadToEndAsync(ct)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public async Task T129_fila_cheia_recusa_na_hora_e_o_prazo_encerra_quem_espera_sem_perder_a_linha_em_gravacao()
    {
        var ct = TestContext.Current.CancellationToken;
        using var ponto = new PontoFalhaControlado();
        using var escritor = Criar(ponto, filaMaxima: 2);
        ponto.Travar(PontoFalhaApi.GravacaoAuditoria);
        var cronometro = Stopwatch.StartNew();

        // Uma linha em gravação e duas na fila: a quarta encontra a fila cheia.
        var aceitas = Enumerable.Range(0, 3).Select(i => Task.Run(() => escritor.RegistrarAsync(Linha(i), ct), ct)).ToArray();
        await EsperarAsync(() => ponto.Travadas == 1 && escritor.Pendentes == 3, ct);
        await Assert.ThrowsAsync<AuditoriaIndisponivelException>(() => escritor.RegistrarAsync(Linha(3), ct));
        Assert.True(cronometro.Elapsed < TimeSpan.FromSeconds(0.9), "a recusa por fila cheia não espera o prazo");

        foreach (var aceita in aceitas)
        {
            var falha = await Assert.ThrowsAsync<AuditoriaIndisponivelException>(() => aceita);
            Assert.DoesNotContain(_raiz, falha.Message, StringComparison.OrdinalIgnoreCase);
        }

        Assert.InRange(cronometro.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(8));
        Assert.Equal(1, ponto.Travadas);

        // Disco de volta: a gravação abandonada termina inteira e a seguinte vem depois dela, sem mistura nem corte.
        ponto.Destravar();
        await escritor.RegistrarAsync(Linha(4), ct);
        var linhas = await File.ReadAllLinesAsync(escritor.Caminho, ct);
        Assert.Equal(2, linhas.Length);
        Assert.All(linhas, l => Assert.Matches(ContratoAuditoria.Linha, l));
        Assert.Contains("arquivo=arquivo_4.txt", linhas[1], StringComparison.Ordinal);
        Assert.Equal(0, escritor.Pendentes);
    }

    private static LinhaAuditoria Linha(int i) =>
        LinhaAuditoria.Integracao("10.0.0.1", $"arquivo_{i}.txt", null, ResultadoRecebimento.Invalido);

    private static async Task EsperarAsync(Func<bool> condicao, CancellationToken ct)
    {
        var limite = DateTime.UtcNow.AddSeconds(5);
        while (!condicao() && DateTime.UtcNow < limite)
        {
            await Task.Delay(5, ct);
        }

        Assert.True(condicao());
    }

    private EscritorAuditoria Criar(IPontoFalhaApi? ponto = null, int filaMaxima = 1024) => new(
        Options.Create(new ArmazenamentoOptions
        {
            DiretorioDados = _raiz,
            FilaMaximaAuditoria = filaMaxima,
            TimeoutAuditoriaSegundos = ponto is null ? 30 : 1,
        }),
        ponto ?? new PontoFalhaApiNulo(),
        new FakeTimeProvider(DateTimeOffset.UtcNow));
}
