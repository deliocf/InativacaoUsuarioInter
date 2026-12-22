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
        Assert.Equal(8, auditoria.Length);
        Assert.All(auditoria[..5], l => Assert.EndsWith(
            $"| origem={Origem} | arquivo=a.txt | sha256=- | resultado=NAO_AUTORIZADO", l, StringComparison.Ordinal));

        // T089: o início do bloqueio fica na auditoria com o IP, mesmo que a origem pare de enviar.
        Assert.EndsWith($"| origem={Origem} | arquivo=- | sha256=- | resultado=BLOQUEADO", auditoria[5], StringComparison.Ordinal);
        Assert.Contains($"| origem={Origem} |", auditoria[6], StringComparison.Ordinal);
        Assert.EndsWith("resultado=BLOQUEADO", auditoria[6], StringComparison.Ordinal);
        Assert.Contains($"| origem={OutraOrigem} | arquivo=a.txt |", auditoria[7], StringComparison.Ordinal);
        Assert.EndsWith("resultado=CRIADO", auditoria[7], StringComparison.Ordinal);
        Assert.All(auditoria, l => Assert.DoesNotContain(TokenTentado, l, StringComparison.Ordinal));
        Assert.All(auditoria, l => Assert.DoesNotContain(api.Token, l, StringComparison.Ordinal));
    }

    [Fact]
    public async Task T119_requisicoes_abertas_antes_do_bloqueio_tambem_recebem_429_sem_validar_o_token()
    {
        var ct = TestContext.Current.CancellationToken;

        // Development: o injetor do ambiente Testing lê o formulário antes do endpoint e esconderia o caso.
        await using var api = await FabricaApi.IniciarAsync(o => o.Ambiente = "Development", cancelamento: ct);
        var limitador = api.Obter<APICondominio.Recebimento.LimitadorConcorrencia>();
        using var cliente = api.CriarCliente();
        var corpos = Enumerable.Range(0, 8)
            .Select(i => new CorpoSegurado($"a{i}.txt", "x", i == 7 ? api.Token : TokenTentado)).ToArray();
        var envios = corpos.Select(c => cliente.PostAsync("/api/arquivos", c, ct)).ToArray();

        // Todas já passaram da checagem de origem (etapa 2) e ocupam uma vaga, esperando o resto do corpo.
        var limite = DateTime.UtcNow.AddSeconds(20);
        while (limitador.EmExecucao < corpos.Length && DateTime.UtcNow < limite)
        {
            await Task.Delay(20, ct);
        }

        Assert.Equal(corpos.Length, limitador.EmExecucao);
        var codigos = new List<int>();
        for (var i = 0; i < corpos.Length; i++)
        {
            corpos[i].Liberar();
            using var resposta = await envios[i];
            codigos.Add((int)resposta.StatusCode);
            if (i >= 5)
            {
                await ApiArquivosContratoTests.AssertRespostaAsync(resposta, HttpStatusCode.TooManyRequests, "BLOQUEADO", "ORIGEM_BLOQUEADA", ct);
                Assert.InRange(Assert.IsType<TimeSpan>(resposta.Headers.RetryAfter?.Delta).TotalSeconds, 1, 15 * 60);
            }
        }

        Assert.Equal([401, 401, 401, 401, 401, 429, 429, 429], codigos);
        Assert.Empty(api.ArquivosEntrada());
        var auditoria = api.LerAuditoria();
        Assert.Equal(5, auditoria.Count(l => l.EndsWith("resultado=NAO_AUTORIZADO", StringComparison.Ordinal)));
        Assert.Equal(4, auditoria.Count(l => l.EndsWith("resultado=BLOQUEADO", StringComparison.Ordinal)));
        foreach (var corpo in corpos)
        {
            corpo.Dispose();
        }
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
