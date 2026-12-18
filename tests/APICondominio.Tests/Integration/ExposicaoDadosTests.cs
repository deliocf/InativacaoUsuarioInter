using System.Diagnostics;
using System.Net;
using System.Text;
using APICondominio.Tests.Comum;
using OpenTelemetry.Metrics;

namespace APICondominio.Tests.Integration;

/// <summary>
/// T077 — exposição de dados (CA-23, SC-007): depois de um roteiro com envio, recusa, bloqueio, login, troca de senha e
/// upload, nenhum log, span, métrica, corpo de resposta ou linha de auditoria contém token, senha ou conteúdo de arquivo;
/// os estáticos não expõem caminhos internos e a base não é servida.
/// </summary>
public sealed class ExposicaoDadosTests
{
    private const string ConteudoIntegracao = "22222222222,1,CONTEUDO-SIGILOSO-INTEGRACAO\r\n";
    private const string ConteudoUpload = "33333333333,2,CONTEUDO-SIGILOSO-UPLOAD\r\n";
    private const string TokenErrado = "TOKEN-ERRADO-SIGILOSO-0123456789abcdef";
    private const string SenhaErrada = "SenhaErrada@Sigilosa1";
    private const string NovaSenha = "NovaSenha@Sigilosa2";

    [Fact]
    public async Task CA23_SC007_roteiro_completo_nao_vaza_token_senha_nem_conteudo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        var corpos = new StringBuilder();

        async Task Guardar(HttpResponseMessage resposta)
        {
            corpos.AppendLine(string.Join(';', resposta.Headers.Select(h => h.Key + "=" + string.Join(',', h.Value))));
            corpos.AppendLine(await resposta.Content.ReadAsStringAsync(ct));
        }

        // Integração: aceite e recusas.
        using (var aceite = await api.EnviarAsync("integracao.txt", ConteudoIntegracao, api.Token, cancelamento: ct))
        {
            Assert.Equal(HttpStatusCode.Created, aceite.StatusCode);
            await Guardar(aceite);
        }

        using (var invalido = await api.EnviarAsync("x.exe", ConteudoIntegracao, api.Token, cancelamento: ct))
        {
            await Guardar(invalido);
        }

        // Interface web: login errado, primeiro acesso, troca de senha e upload.
        using var navegador = new NavegadorTeste(api);
        using (var errado = await navegador.EntrarAsync(senha: SenhaErrada))
        {
            await Guardar(errado);
        }

        using (var login = await navegador.EntrarAsync())
        {
            await Guardar(login);
        }

        using (var troca = await navegador.TrocarSenhaAsync(NavegadorTeste.SenhaInicial, NovaSenha))
        {
            await Guardar(troca);
        }

        using (var upload = await navegador.EnviarArquivoAsync("upload.txt", Encoding.UTF8.GetBytes(ConteudoUpload)))
        {
            Assert.Contains("recebido com sucesso", await NavegadorTeste.HtmlAsync(upload), StringComparison.Ordinal);
            await Guardar(upload);
        }

        // Por último (bloqueia a origem 127.0.0.1): 5 tokens errados e a recusa por bloqueio.
        for (var i = 0; i < 6; i++)
        {
            using var recusa = await api.EnviarAsync("negado.txt", ConteudoIntegracao, TokenErrado, cancelamento: ct);
            await Guardar(recusa);
        }

        api.ColetarTelemetria();
        var segredos = new[]
        {
            api.Token, TokenErrado, NavegadorTeste.SenhaInicial, SenhaErrada, NovaSenha,
            "CONTEUDO-SIGILOSO-INTEGRACAO", "CONTEUDO-SIGILOSO-UPLOAD",
        };
        var fontes = new Dictionary<string, string>
        {
            ["logs"] = api.Logs.TextoCompleto(),
            ["spans"] = string.Join('\n', api.Spans.Copia().Select(Descrever)),
            ["metricas"] = string.Join('\n', api.Metricas.Copia().Select(Descrever)),
            ["respostas"] = corpos.ToString(),
            ["auditoria"] = string.Join('\n', api.LerAuditoria()),
        };

        Assert.Contains("resultado=BLOQUEADO", fontes["auditoria"], StringComparison.Ordinal);
        Assert.Contains("usuario=Admin", fontes["auditoria"], StringComparison.Ordinal);
        foreach (var (fonte, texto) in fontes)
        {
            Assert.False(string.IsNullOrWhiteSpace(texto), $"Fonte {fonte} vazia: o roteiro não gerou dados para conferir.");
            foreach (var segredo in segredos)
            {
                Assert.False(texto.Contains(segredo, StringComparison.Ordinal), $"'{fonte}' contém um valor sigiloso.");
            }
        }

        // O IP de origem aparece na auditoria. Fora dela, a ausência do IP do cliente é conferida em TelemetriaRecebimentoTests
        // (aqui cliente e servidor são ambos 127.0.0.1).
        Assert.Contains("origem=127.0.0.1", fontes["auditoria"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Estaticos_nao_expoem_caminhos_internos_e_a_base_nao_eh_servida()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var navegador = new NavegadorTeste(api);
        var wwwroot = Path.Combine(FabricaApi.RaizRepositorio(), "src", "APICondominio", "wwwroot");

        foreach (var arquivo in Directory.GetFiles(wwwroot, "*", SearchOption.AllDirectories))
        {
            var texto = await File.ReadAllTextAsync(arquivo, ct);
            Assert.DoesNotContain("DiretorioDados", texto, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("InputFolder", texto, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ProgramData", texto, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("database.db", texto, StringComparison.OrdinalIgnoreCase);
        }

        using (var css = await navegador.GetAsync("/css/site.css"))
        {
            Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        }

        foreach (var caminho in new[] { "/database.db", "/dados/database.db", "/chaves/", "/Logs/log_recebimento.log", "/../dados/database.db" })
        {
            using var resposta = await navegador.GetAsync(caminho);
            Assert.Equal(HttpStatusCode.NotFound, resposta.StatusCode);
        }
    }

    private static string Descrever(Activity span) =>
        span.DisplayName + " " + string.Join(';', span.TagObjects.Select(t => t.Key + "=" + t.Value))
        + " " + string.Join(';', span.Events.Select(e => e.Name + string.Join(',', e.Tags.Select(t => t.Key + "=" + t.Value))));

    private static string Descrever(Metric metrica)
    {
        var texto = new StringBuilder(metrica.Name);
        foreach (ref readonly var ponto in metrica.GetMetricPoints())
        {
            foreach (var tag in ponto.Tags)
            {
                texto.Append(' ').Append(tag.Key).Append('=').Append(tag.Value);
            }
        }

        return texto.ToString();
    }
}
