using InativacaoUsuarioInter.Service.Estado;
using InativacaoUsuarioInter.Tests.Comum;

namespace InativacaoUsuarioInter.Tests.Contract.Replicacao;

/// <summary>
/// T073 + feature 002 T020 + feature 003 T037 — regras da fila de entrega que continuam valendo na v3
/// (specs/003-api-condominio/contracts/entrega-inter.md): fila <c>Output</c>, reconciliação, limpeza só depois de
/// <c>Entregue</c> e arquivos desconhecidos. O destino agora é a APICondominio; a escrita atômica é dela.
/// </summary>
public sealed class ReplicacaoContratoTests(SqlServerFixture sql)
{
    private const string Nome = "20261111103000.txt";
    private const string Conteudo = "22222222222,1,Maria\r\n";

    private async Task<Cenario> CriarComArquivoAsync(CancellationToken ct)
    {
        var cenario = await Cenario.CriarAsync(sql, cancelamento: ct, comApi: true);
        await cenario.Banco.InserirUsuarioAsync("22222222222", 0, cancelamento: ct);
        cenario.Ambiente.Depositar(Nome, Conteudo);
        return cenario;
    }

    [Fact]
    public async Task Entregue_sai_de_Output_e_nada_eh_gravado_no_servidor_do_Condominio()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarComArquivoAsync(ct);

        await cenario.CicloAsync(ct);

        Assert.Equal([Nome], cenario.ApiObrigatoria.ArquivosEntrada());
        Assert.Equal(
            await File.ReadAllBytesAsync(cenario.Ambiente.Pasta("Processed", Nome), ct),
            await File.ReadAllBytesAsync(Path.Combine(cenario.ApiObrigatoria.InputFolder, Nome), ct));
        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
        Assert.False(Directory.Exists(cenario.Ambiente.PastaCondominio("Input")));
        Assert.Equal(0, await cenario.Obter<IArmazenamentoEstado>().ContarEntregasPendentesAsync(ct));
    }

    [Fact]
    public async Task API_ja_com_o_mesmo_conteudo_responde_200_e_a_entrega_eh_concluida()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarComArquivoAsync(ct);
        Directory.CreateDirectory(cenario.ApiObrigatoria.InputFolder);
        await File.WriteAllTextAsync(Path.Combine(cenario.ApiObrigatoria.InputFolder, Nome), Conteudo, ct);

        await cenario.CicloAsync(ct);
        await cenario.CicloAsync(ct);

        Assert.Equal([Nome], cenario.ApiObrigatoria.ArquivosEntrada());
        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
        Assert.EndsWith("resultado=IDENTICO", Assert.Single(cenario.ApiObrigatoria.LerAuditoria()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conteudo_diferente_na_API_aguarda_na_fila_e_entrega_com_nome_original_depois_de_consumido()
    {
        // Nunca renomear nem sobrescrever no Condomínio: 409 → a entrega espera na fila Output.
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarComArquivoAsync(ct);
        var destino = cenario.ApiObrigatoria.InputFolder;
        Directory.CreateDirectory(destino);
        await File.WriteAllTextAsync(Path.Combine(destino, Nome), "outro conteudo", ct);

        await cenario.CicloAsync(ct);
        await cenario.CicloAsync(ct);

        Assert.Equal("outro conteudo", await File.ReadAllTextAsync(Path.Combine(destino, Nome), ct));
        Assert.Equal([Nome], cenario.Ambiente.Arquivos("Output"));
        Assert.Equal(1, await cenario.Obter<IArmazenamentoEstado>().ContarEntregasPendentesAsync(ct));

        // O Condomínio consumiu o arquivo anterior: a entrega sai com o nome original.
        File.Delete(Path.Combine(destino, Nome));
        await cenario.CicloAsync(ct);

        Assert.Equal(Conteudo, await File.ReadAllTextAsync(Path.Combine(destino, Nome), ct));
        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
        Assert.Equal(0, await cenario.Obter<IArmazenamentoEstado>().ContarEntregasPendentesAsync(ct));
    }

    [Fact]
    public async Task API_fora_do_ar_mantem_na_fila_sem_bloquear_a_entrada_e_entrega_depois()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarComArquivoAsync(ct);
        await cenario.ApiObrigatoria.PararAsync();

        var resumo = await cenario.CicloAsync(ct);

        Assert.Equal(0, resumo.ArquivosComErro);
        Assert.Empty(cenario.Ambiente.Arquivos("Input"));
        Assert.Equal([Nome], cenario.Ambiente.Arquivos("Processed"));
        Assert.Equal([Nome], cenario.Ambiente.Arquivos("Output"));

        await cenario.ApiObrigatoria.IniciarAsync(ct);

        // As falhas podem ter aberto o circuito api-condominio (pausa de 5 s no ambiente de teste).
        await Task.Delay(TimeSpan.FromSeconds(5.5), ct);
        await cenario.CicloAsync(ct);

        Assert.Equal([Nome], cenario.ApiObrigatoria.ArquivosEntrada());
        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
    }

    [Fact]
    public async Task Pendentes_falhas_e_arquivos_desconhecidos_nunca_sao_entregues()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await CriarComArquivoAsync(ct);
        cenario.Ambiente.Depositar("falho.txt", "77777777777,1,Sem cadastro\r\n");
        Directory.CreateDirectory(cenario.Ambiente.Pasta("Output"));
        await File.WriteAllTextAsync(cenario.Ambiente.Pasta("Output", "manual.txt"), "22222222222,1,Copiado a mao\r\n", ct);

        await cenario.CicloAsync(ct);

        Assert.Equal([Nome], cenario.ApiObrigatoria.ArquivosEntrada());
        Assert.Equal(["manual.txt"], cenario.Ambiente.Arquivos("Output"));
        Assert.Contains("falho.txt", cenario.Ambiente.Arquivos("Fail"));
    }
}
