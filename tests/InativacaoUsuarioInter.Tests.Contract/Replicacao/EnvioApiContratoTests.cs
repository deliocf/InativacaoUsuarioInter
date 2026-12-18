using System.Text;
using InativacaoUsuarioInter.Service.Estado;
using InativacaoUsuarioInter.Tests.Comum;

namespace InativacaoUsuarioInter.Tests.Contract.Replicacao;

/// <summary>
/// T037 — o que o Inter envia à APICondominio (specs/003-api-condominio/contracts/entrega-inter.md, "O que é entregue"):
/// exatamente <c>NomeArquivo</c>, <c>Dados</c> e <c>TokenAcesso</c>, com o nome original e os bytes da fila sem BOM, e
/// nenhum cabeçalho <c>traceparent</c>.
/// </summary>
public sealed class EnvioApiContratoTests(SqlServerFixture sql)
{
    [Fact]
    public async Task Envia_exatamente_os_tres_campos_com_nome_original_e_sem_traceparent()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await Cenario.CriarAsync(sql, cancelamento: ct, comApi: true);
        await cenario.Banco.InserirUsuarioAsync("22222222222", 0, cancelamento: ct);
        cenario.Ambiente.Depositar("movimento_010.txt", "22222222222,1,João Conceição\r\n");

        await cenario.CicloAsync(ct);

        var api = cenario.ApiObrigatoria;
        Assert.Equal(["movimento_010.txt"], api.ArquivosEntrada());
        Assert.Equal(["Dados", "NomeArquivo", "TokenAcesso"], Assert.Single(api.Injetor.CamposFormulario));
        var cabecalhos = Assert.Single(api.Injetor.Cabecalhos);
        Assert.False(cabecalhos.ContainsKey("traceparent"));
        Assert.False(cabecalhos.ContainsKey("tracestate"));

        // TokenAcesso = APICondominio:Token (senão seria 401) e Dados = bytes da fila, decodificados em UTF-8.
        Assert.EndsWith("| arquivo=movimento_010.txt | sha256=" + Sha(cenario.Ambiente.Pasta("Processed", "movimento_010.txt")) + " | resultado=CRIADO",
            Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
        var entregue = await cenario.Obter<IArmazenamentoEstado>().ContarEntregasPendentesAsync(ct);
        Assert.Equal(0, entregue);
    }

    [Fact]
    public async Task Json_mantem_a_extensao_e_BOM_da_fila_eh_descartado()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await Cenario.CriarAsync(sql, cancelamento: ct, comApi: true);
        await cenario.Banco.InserirUsuarioAsync("22222222222", 0, cancelamento: ct);
        cenario.Ambiente.Depositar("lista.json", """[{"cpf":"22222222222","id_responsavel":"1","nome_responsavel":"Maria"}]""");

        await cenario.CicloAsync(ct);

        var api = cenario.ApiObrigatoria;
        Assert.Equal(["lista.json"], api.ArquivosEntrada());
        var processado = await File.ReadAllBytesAsync(cenario.Ambiente.Pasta("Processed", "lista.json"), ct);
        var semBom = processado.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? processado[Encoding.UTF8.Preamble.Length..] : processado;
        var recebido = await File.ReadAllBytesAsync(Path.Combine(api.InputFolder, "lista.json"), ct);
        Assert.Equal(semBom, recebido);
        Assert.False(recebido.AsSpan().StartsWith(Encoding.UTF8.Preamble));
    }

    private static string Sha(string caminho) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(caminho)));
}
