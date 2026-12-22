using APICondominio.Tests.Comum;

namespace APICondominio.Tests.Integration;

/// <summary>
/// T111 — cliente que desiste no meio do corpo: a tentativa é auditada como <c>FALHA</c> (contracts/auditoria-recebimento.md
/// "Tentativa interrompida", FR-031), nunca como formulário inválido, e nada é gravado.
/// </summary>
public sealed class AbortoClienteTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Integracao_interrompida_no_meio_do_corpo_eh_auditada_como_FALHA(bool abrupto)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        await ClienteAbortado.EnviarEAbortarAsync(api.BaseHttps, "/api/arquivos", cookie: null, abrupto, ct);

        var linha = Assert.Single(await ClienteAbortado.EsperarAuditoriaAsync(api, ct));
        Assert.Contains("| integracao |", linha, StringComparison.Ordinal);
        Assert.EndsWith("| arquivo=- | sha256=- | resultado=FALHA", linha, StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Upload_interrompido_no_meio_do_corpo_eh_auditado_como_FALHA(bool abrupto)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();

        await ClienteAbortado.EnviarEAbortarAsync(api.BaseHttps, "/", navegador.Cookies.GetCookieHeader(api.BaseHttps), abrupto, ct);

        var linha = Assert.Single(await ClienteAbortado.EsperarAuditoriaAsync(api, ct));
        Assert.Contains("| upload | usuario=Admin | arquivo=- | sha256=- | resultado=FALHA", linha, StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
    }
}
