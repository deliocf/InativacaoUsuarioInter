using System.Security.Cryptography;
using System.Text;
using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Resiliencia;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace APICondominio.Tests.Integration;

/// <summary>T010 — gravação atômica e idempotente em pasta temporária real (research R-06, FR-008, FR-009, CA-20).</summary>
public sealed class GravadorDestinoTests : IDisposable
{
    private readonly string _raiz = Path.Combine(Path.GetTempPath(), "apicondominio-testes", Guid.NewGuid().ToString("N")[..12]);

    public GravadorDestinoTests() => Directory.CreateDirectory(_raiz);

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
    public async Task Arquivo_novo_eh_CRIADO_em_UTF8_sem_BOM()
    {
        var ct = TestContext.Current.CancellationToken;
        const string dados = "12345678901;1;Maria Eduarda\r\nJoão;Ação";

        var resultado = await Criar().GravarTextoAsync("movimento_001.txt", dados, ct);

        Assert.Equal(ResultadoRecebimento.Criado, resultado.Resultado);
        Assert.Equal("movimento_001.txt", resultado.NomeFinal);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(_raiz, "movimento_001.txt"), ct);
        Assert.Equal(new UTF8Encoding(false).GetBytes(dados), bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), resultado.Sha256);
        Assert.Empty(Temporarios());
    }

    [Fact]
    public async Task Mesmo_nome_e_mesmo_conteudo_eh_IDENTICO_sem_regravar()
    {
        var ct = TestContext.Current.CancellationToken;
        var gravador = Criar();
        await gravador.GravarTextoAsync("a.txt", "conteudo", ct);
        var caminho = Path.Combine(_raiz, "a.txt");
        var antes = File.GetLastWriteTimeUtc(caminho);
        File.SetLastWriteTimeUtc(caminho, antes.AddHours(-2));

        var resultado = await gravador.GravarTextoAsync("a.txt", "conteudo", ct);

        Assert.Equal(ResultadoRecebimento.Identico, resultado.Resultado);
        Assert.Equal(antes.AddHours(-2), File.GetLastWriteTimeUtc(caminho));
        Assert.Empty(Temporarios());
    }

    [Fact]
    public async Task Mesmo_nome_e_conteudo_diferente_eh_CONFLITO_com_original_intacto()
    {
        var ct = TestContext.Current.CancellationToken;
        var gravador = Criar();
        await gravador.GravarTextoAsync("a.txt", "original", ct);

        var resultado = await gravador.GravarTextoAsync("a.txt", "outro", ct);

        Assert.Equal(ResultadoRecebimento.Conflito, resultado.Resultado);
        Assert.Equal(CodigosRecebimento.Conflito, resultado.Codigo);
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(_raiz, "a.txt"), ct));
        Assert.Empty(Temporarios());
    }

    [Fact]
    public async Task Upload_preserva_os_bytes_exatamente()
    {
        var ct = TestContext.Current.CancellationToken;
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("ação;ü\n"), 0x00, 0xFF];
        using var fluxo = new MemoryStream(bytes);

        var resultado = await Criar().GravarBytesAsync("lista.json", fluxo, bytes.Length, ct);

        Assert.Equal(ResultadoRecebimento.Criado, resultado.Resultado);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(_raiz, "lista.json"), ct));
    }

    [Fact]
    public async Task T086_Final_que_eh_link_simbolico_eh_NOME_INVALIDO_sem_ler_o_alvo()
    {
        var ct = TestContext.Current.CancellationToken;
        var alvo = Path.Combine(Path.GetTempPath(), "apicondominio-testes", "alvo-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(alvo, "conteudo", ct);
        try
        {
            try
            {
                File.CreateSymbolicLink(Path.Combine(_raiz, "a.txt"), alvo);
            }
            catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
            {
                Assert.Skip($"O sistema não permitiu criar o link simbólico ({excecao.GetType().Name}).");
            }

            // Mesmo conteúdo do alvo: se o link fosse lido, o resultado seria IDENTICO.
            var resultado = await Criar().GravarTextoAsync("a.txt", "conteudo", ct);

            Assert.Equal(ResultadoRecebimento.Invalido, resultado.Resultado);
            Assert.Equal(CodigosRecebimento.NomeInvalido, resultado.Codigo);
            Assert.Equal("conteudo", await File.ReadAllTextAsync(alvo, ct));
        }
        finally
        {
            File.Delete(alvo);
        }
    }

    [Fact]
    public async Task CA20_vinte_gravacoes_simultaneas_com_mesmo_conteudo_criam_exatamente_um()
    {
        var ct = TestContext.Current.CancellationToken;
        var gravador = Criar();

        var resultados = await Task.WhenAll(Enumerable.Range(0, 20).Select(
            _ => Task.Run(() => gravador.GravarTextoAsync("concorrente.txt", "mesmo conteudo", ct), ct)));

        Assert.Single(resultados, r => r.Resultado == ResultadoRecebimento.Criado);
        Assert.Equal(19, resultados.Count(r => r.Resultado == ResultadoRecebimento.Identico));
        Assert.Equal(["concorrente.txt"], Directory.GetFiles(_raiz).Select(Path.GetFileName));
    }

    [Fact]
    public async Task CA20_vinte_gravacoes_simultaneas_com_conteudos_diferentes_criam_um_e_recusam_os_demais()
    {
        var ct = TestContext.Current.CancellationToken;
        var gravador = Criar();

        var resultados = await Task.WhenAll(Enumerable.Range(0, 20).Select(
            i => Task.Run(async () => (Indice: i, Resultado: await gravador.GravarTextoAsync("concorrente.txt", $"conteudo {i}", ct)), ct)));

        var vencedor = Assert.Single(resultados, r => r.Resultado.Resultado == ResultadoRecebimento.Criado);
        Assert.Equal(19, resultados.Count(r => r.Resultado.Resultado == ResultadoRecebimento.Conflito));
        Assert.Equal($"conteudo {vencedor.Indice}", await File.ReadAllTextAsync(Path.Combine(_raiz, "concorrente.txt"), ct));
        Assert.Empty(Temporarios());
    }

    [Theory]
    [InlineData("..\\fora.txt")]
    [InlineData("../fora.txt")]
    [InlineData("sub\\..\\..\\fora.txt")]
    public async Task Caminho_fora_da_raiz_nunca_eh_gravado(string nome)
    {
        var ct = TestContext.Current.CancellationToken;

        var resultado = await Criar().GravarTextoAsync(nome, "x", ct);

        Assert.Equal(ResultadoRecebimento.Invalido, resultado.Resultado);
        Assert.Equal(CodigosRecebimento.NomeInvalido, resultado.Codigo);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_raiz)!, "fora.txt")));
        Assert.Empty(Directory.GetFiles(_raiz));
    }

    private string[] Temporarios() => Directory.GetFiles(_raiz, "*" + GravadorDestino.SufixoTemporario);

    private GravadorDestino Criar() => new(
        Options.Create(new InputFolderOptions { Path = _raiz }),
        new PipelineDestino(Options.Create(new ResilienciaDestinoOptions { AtrasoBaseMs = 10, AtrasoMaximoMs = 20 })),
        new PontoFalhaApiNulo(),
        NullLogger<GravadorDestino>.Instance);
}
