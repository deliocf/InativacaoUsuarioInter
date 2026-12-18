using System.Net;
using APICondominio.Tests.Comum;

namespace APICondominio.Tests.Contract;

/// <summary>T023 — contrato de <c>GET /saude</c> (contracts/api-arquivos.md, "Saúde"): anônimo e sem detalhes.</summary>
public sealed class SaudeContratoTests
{
    [Fact]
    public async Task Saude_responde_ok_anonimo_quando_destino_e_auditoria_estao_acessiveis()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();

        using var resposta = await cliente.GetAsync("/saude", ct);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Equal("application/json", resposta.Content.Headers.ContentType?.MediaType);
        Assert.Equal("""{"status":"ok"}""", await resposta.Content.ReadAsStringAsync(ct));
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task Saude_responde_503_sem_detalhes_quando_o_destino_some()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        Directory.Delete(api.InputFolder, recursive: true);

        using var resposta = await cliente.GetAsync("/saude", ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
        Assert.Equal("""{"status":"indisponivel"}""", await resposta.Content.ReadAsStringAsync(ct));
    }

    [Fact]
    public async Task Saude_responde_503_quando_o_diretorio_da_auditoria_some()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        Directory.Delete(Path.Combine(api.DiretorioDados, "Logs"), recursive: true);

        using var resposta = await cliente.GetAsync("/saude", ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resposta.StatusCode);
    }
}
