using System.Net;
using APICondominio.Tests.Comum;
using APICondominio.Tests.Contract;

namespace APICondominio.Tests.Integration;

/// <summary>T027 — limite de tentativas por origem atrás de proxy confiável (FR-002a, SC-006a, research R-08).</summary>
public sealed class ProtecaoTokenTests
{
    private const string Origem = "203.0.113.10";
    private const string OutraOrigem = "198.51.100.7";
    private const string TokenTentado = "token-tentado-que-nao-pode-aparecer";

    [Fact]
    public async Task Cinco_tokens_errados_bloqueiam_a_origem_e_outra_origem_segue_livre()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(o => o.Configuracao["Rede:ProxiesConfiaveis:0"] = "127.0.0.1", cancelamento: ct);

        for (var i = 0; i < 5; i++)
        {
            using var recusa = await api.EnviarAsync("a.txt", "x", TokenTentado, Origem, cancelamento: ct);
            Assert.Equal(HttpStatusCode.Unauthorized, recusa.StatusCode);
        }

        // Token correto e corpo acima do limite: 429 (e não 413) prova que o corpo nem foi lido.
        using var bloqueada = await api.EnviarAsync(
            "a.txt", new string('x', 3 * 1_048_576), api.Token, Origem, cancelamento: ct, esperarContinue: true);
        await ApiArquivosContratoTests.AssertRespostaAsync(bloqueada, HttpStatusCode.TooManyRequests, "BLOQUEADO", "ORIGEM_BLOQUEADA", ct);
        Assert.InRange(Assert.IsType<TimeSpan>(bloqueada.Headers.RetryAfter?.Delta).TotalSeconds, 1, 15 * 60);

        using var outra = await api.EnviarAsync("a.txt", "x", api.Token, OutraOrigem, cancelamento: ct);
        Assert.Equal(HttpStatusCode.Created, outra.StatusCode);

        var auditoria = api.LerAuditoria();
        Assert.Equal(7, auditoria.Length);
        Assert.All(auditoria[..5], l => Assert.EndsWith(
            $"| origem={Origem} | arquivo=a.txt | sha256=- | resultado=NAO_AUTORIZADO", l, StringComparison.Ordinal));
        Assert.Contains($"| origem={Origem} |", auditoria[5], StringComparison.Ordinal);
        Assert.EndsWith("resultado=BLOQUEADO", auditoria[5], StringComparison.Ordinal);
        Assert.Contains($"| origem={OutraOrigem} | arquivo=a.txt |", auditoria[6], StringComparison.Ordinal);
        Assert.EndsWith("resultado=CRIADO", auditoria[6], StringComparison.Ordinal);
        Assert.All(auditoria, l => Assert.DoesNotContain(TokenTentado, l, StringComparison.Ordinal));
        Assert.All(auditoria, l => Assert.DoesNotContain(api.Token, l, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sem_proxies_confiaveis_X_Forwarded_For_eh_ignorado()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);

        for (var i = 0; i < 5; i++)
        {
            (await api.EnviarAsync("a.txt", "x", TokenTentado, $"203.0.113.{i + 20}", cancelamento: ct)).Dispose();
        }

        using var resposta = await api.EnviarAsync("a.txt", "x", api.Token, OutraOrigem, cancelamento: ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, resposta.StatusCode);
        Assert.All(api.LerAuditoria(), l => Assert.Contains("| origem=127.0.0.1 |", l, StringComparison.Ordinal));
    }
}
