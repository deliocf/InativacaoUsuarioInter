using System.Net;
using System.Text;
using APICondominio.Recebimento;
using APICondominio.Tests.Comum;
using Microsoft.Extensions.DependencyInjection;

namespace APICondominio.Tests.Integration;

/// <summary>T067 — upload manual pela interface web (US5; CA-13, CA-14; FR-015; contracts/interface-web.md).</summary>
public sealed class UploadTests
{
    private static async Task<(FabricaApi Api, NavegadorTeste Navegador)> AutenticadoAsync(Action<OpcoesFabricaApi>? ajustar = null)
    {
        var api = await FabricaApi.IniciarAsync(ajustar, cancelamento: TestContext.Current.CancellationToken);
        var navegador = new NavegadorTeste(api);
        await navegador.PrimeiroAcessoAsync();
        return (api, navegador);
    }

    [Theory]
    [InlineData("lista.txt")]
    [InlineData("lista.json")]
    public async Task CA13_txt_e_json_sao_gravados_com_o_mesmo_nome_e_os_mesmos_bytes(string nome)
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;
        byte[] conteudo = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("22222222222,1,João da Conceição\r\n")];

        using var resposta = await navegador.EnviarArquivoAsync(nome, conteudo);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains($"Arquivo {nome} recebido com sucesso.", await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
        Assert.Equal(conteudo, await File.ReadAllBytesAsync(Path.Combine(api.InputFolder, nome), TestContext.Current.CancellationToken));
        var linha = Assert.Single(api.LerAuditoria());
        Assert.Contains(" | upload | usuario=Admin | arquivo=" + nome + " | ", linha, StringComparison.Ordinal);
        Assert.EndsWith("resultado=CRIADO", linha, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x.exe", "Arquivo inválido: extensão não permitida (somente .txt e .json)")]
    [InlineData("sem-extensao", "Arquivo inválido: extensão não permitida (somente .txt e .json)")]
    [InlineData("CON.txt", "Arquivo inválido: nome inválido")]
    [InlineData("a.tmp", "Arquivo inválido: nome inválido")]
    public async Task CA14_extensao_ou_nome_invalido_eh_recusado_no_servidor_sem_gravacao(string nome, string mensagem)
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;

        using var resposta = await navegador.EnviarArquivoAsync(nome, "conteudo"u8.ToArray());

        Assert.Contains(mensagem, await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
        Assert.EndsWith("resultado=INVALIDO", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Arquivo_vazio_e_nenhum_arquivo_selecionado_sao_recusados()
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;

        using var vazio = await navegador.EnviarArquivoAsync("vazio.txt", []);
        using var nenhum = await navegador.EnviarArquivoAsync(null, null);

        Assert.Contains("Arquivo inválido: arquivo vazio", await NavegadorTeste.HtmlAsync(vazio), StringComparison.Ordinal);
        Assert.Contains("Arquivo inválido: nenhum arquivo selecionado", await NavegadorTeste.HtmlAsync(nenhum), StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
    }

    [Fact]
    public async Task Acima_do_limite_eh_recusado_sem_gravacao()
    {
        var (api, navegador) = await AutenticadoAsync(o => o.Configuracao["Recebimento:TamanhoMaximoBytes"] = "2048");
        await using var _ = api;
        using var __ = navegador;

        using var resposta = await navegador.EnviarArquivoAsync("grande.txt", new byte[2049]);

        Assert.Contains("Arquivo maior que o limite de 2 KB.", await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
        Assert.EndsWith("resultado=GRANDE_DEMAIS", Assert.Single(api.LerAuditoria()), StringComparison.Ordinal);
    }

    [Fact]
    public async Task T082_muito_acima_do_limite_mostra_GRANDE_DEMAIS_e_audita_sem_gravar()
    {
        var (api, navegador) = await AutenticadoAsync(o => o.Configuracao["Recebimento:TamanhoMaximoBytes"] = "2048");
        await using var _ = api;
        using var __ = navegador;

        // Acima do limite da requisição (TamanhoMaximoBytes + 64 KiB): a leitura do formulário falha antes do arquivo.
        using var resposta = await navegador.EnviarArquivoAsync("enorme.txt", new byte[2048 + 65_536 + 4096]);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains("Arquivo maior que o limite de 2 KB.", await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
        var linha = Assert.Single(api.LerAuditoria());
        Assert.Contains("| upload | usuario=Admin |", linha, StringComparison.Ordinal);
        Assert.EndsWith("resultado=GRANDE_DEMAIS", linha, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sem_sessao_com_troca_pendente_ou_sem_antiforgery_nao_grava()
    {
        await using var api = await FabricaApi.IniciarAsync(cancelamento: TestContext.Current.CancellationToken);
        using var navegador = new NavegadorTeste(api);

        // Sem sessão (token de uma página anônima).
        using (var semSessao = await navegador.EnviarArquivoAsync("a.txt", "x"u8.ToArray(), paginaToken: "/Login"))
        {
            Assert.Equal(HttpStatusCode.Redirect, semSessao.StatusCode);
            Assert.StartsWith("/Login", semSessao.Headers.Location!.PathAndQuery(), StringComparison.OrdinalIgnoreCase);
        }

        // Com troca pendente.
        using (var login = await navegador.EntrarAsync())
        {
            Assert.Equal("/TrocarSenha", login.Headers.Location?.OriginalString);
        }

        using (var pendente = await navegador.EnviarArquivoAsync("a.txt", "x"u8.ToArray(), paginaToken: "/TrocarSenha"))
        {
            Assert.Equal(HttpStatusCode.Redirect, pendente.StatusCode);
            Assert.Equal("/TrocarSenha", pendente.Headers.Location?.OriginalString);
        }

        // Sem antiforgery.
        using (var troca = await navegador.TrocarSenhaAsync(NavegadorTeste.SenhaInicial, "Nova@Senha123"))
        {
            Assert.Equal(HttpStatusCode.Redirect, troca.StatusCode);
        }

        using var semToken = await navegador.EnviarArquivoAsync("a.txt", "x"u8.ToArray(), comToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, semToken.StatusCode);

        // Sem efeito no destino; a tentativa do usuário autenticado é auditada em melhor esforço (T101, SC-007a).
        Assert.Empty(api.ArquivosEntrada());
        Assert.Equal(["upload | usuario=Admin | arquivo=- | sha256=- | resultado=INVALIDO"], api.LerAuditoria().Select(SemPrefixo));
    }

    [Theory]
    [InlineData("text/plain", "x")]
    [InlineData(null, "")]
    [InlineData("application/json", "{}")]
    public async Task T099_POST_sem_conteudo_de_formulario_responde_400_sem_gravar(string? tipo, string corpo)
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;
        using var conteudo = new StringContent(corpo);
        conteudo.Headers.ContentType = tipo is null ? null : new System.Net.Http.Headers.MediaTypeHeaderValue(tipo);

        using var resposta = await navegador.Cliente.PostAsync(new Uri(api.BaseHttps, "/"), conteudo, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        Assert.Empty(api.ArquivosEntrada());
        Assert.Equal(["upload | usuario=Admin | arquivo=- | sha256=- | resultado=INVALIDO"], api.LerAuditoria().Select(SemPrefixo));
        AssertTelemetriaUpload(api, "definitiva", "ANTIFORGERY_INVALIDO", "INVALIDO");
    }

    [Fact]
    public async Task T113_formulario_acima_do_limite_sem_token_nao_grava_e_audita_GRANDE_DEMAIS()
    {
        var (api, navegador) = await AutenticadoAsync(o => o.Configuracao["Recebimento:TamanhoMaximoBytes"] = "2048");
        await using var _ = api;
        using var __ = navegador;

        // Sem token e acima do limite da requisição: o token não pode ser lido; nada é gravado e a tentativa é auditada.
        using var resposta = await navegador.EnviarArquivoAsync("enorme.txt", new byte[2048 + 65_536 + 4096], comToken: false);

        Assert.Equal(HttpStatusCode.OK, resposta.StatusCode);
        Assert.Contains("Arquivo maior que o limite de 2 KB.", await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
        Assert.Empty(api.ArquivosEntrada());
        Assert.Equal(["upload | usuario=Admin | arquivo=- | sha256=- | resultado=GRANDE_DEMAIS"], api.LerAuditoria().Select(SemPrefixo));
    }

    [Fact]
    public async Task T107_recusa_por_antiforgery_tem_span_raiz_e_metrica()
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;

        using var resposta = await navegador.EnviarArquivoAsync("a.txt", "x"u8.ToArray(), comToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, resposta.StatusCode);
        AssertTelemetriaUpload(api, "definitiva", "ANTIFORGERY_INVALIDO", "INVALIDO");
    }

    [Fact]
    public async Task T100_excecao_inesperada_no_upload_grava_auditoria_FALHA_sem_arquivo_final()
    {
        using var ponto = new PontoFalhaControlado();
        var (api, navegador) = await AutenticadoAsync(o => o.Servicos = s => s.AddSingleton<IPontoFalhaApi>(ponto));
        await using var _ = api;
        using var __ = navegador;
        ponto.SimularQueda();

        using var resposta = await navegador.EnviarArquivoAsync("queda.txt", "12345678901;1;Maria"u8.ToArray());

        Assert.Equal(HttpStatusCode.InternalServerError, resposta.StatusCode);

        // A queda simulada é depois do temporário (como um crash): o nome final nunca aparece; o temporário é limpo na partida.
        Assert.All(api.ArquivosEntrada(), a => Assert.EndsWith(GravadorDestino.SufixoTemporario, a, StringComparison.Ordinal));
        var linha = Assert.Single(api.LerAuditoria());
        Assert.Contains("| upload | usuario=Admin | arquivo=queda.txt |", linha, StringComparison.Ordinal);
        Assert.EndsWith("resultado=FALHA", linha, StringComparison.Ordinal);
        var span = AssertTelemetriaUpload(api, "transitoria", "ERRO_INTERNO", "FALHA");
        Assert.Equal("queda.txt", span.GetTagItem("arquivo"));

        // T120: o código mostrado na página de erro localiza o trace do upload.
        Assert.Contains($"<code>{span.TraceId.ToHexString()}</code>", await NavegadorTeste.HtmlAsync(resposta), StringComparison.Ordinal);
    }

    /// <summary>Princípio IV (T107): todo POST de upload tem span raiz com resultado e entra nas métricas.</summary>
    private static System.Diagnostics.Activity AssertTelemetriaUpload(FabricaApi api, string classe, string status, string resultado)
    {
        api.ColetarTelemetria();
        var span = Assert.Single(api.Spans.Copia(), s => s.DisplayName == "recebimento.upload");
        Assert.Null(span.Parent);
        Assert.Equal("upload", span.GetTagItem("canal"));
        Assert.Equal("apicondominio", span.GetTagItem("instancia"));
        Assert.Equal(classe, span.GetTagItem("resultado"));
        Assert.Equal(status, span.GetTagItem("status_detalhado"));
        Assert.True(MetricasTeste.Tem(api, "recebimentos", "upload", resultado));
        Assert.True(MetricasTeste.Tem(api, "recebimento.duracao", "upload", resultado));
        return span;
    }

    /// <summary>Linha de auditoria sem o carimbo de data e hora.</summary>
    private static string SemPrefixo(string linha) => linha[(linha.IndexOf(" | ", StringComparison.Ordinal) + 3)..];

    [Fact]
    public async Task Mesmo_nome_e_conteudo_ja_havia_sido_recebido_e_outro_conteudo_eh_conflito_com_o_original_intacto()
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;
        var original = "22222222222,1,Maria\r\n"u8.ToArray();
        using (var primeiro = await navegador.EnviarArquivoAsync("a.txt", original))
        {
            Assert.Contains("recebido com sucesso", await NavegadorTeste.HtmlAsync(primeiro), StringComparison.Ordinal);
        }

        using var igual = await navegador.EnviarArquivoAsync("a.txt", original);
        using var diferente = await navegador.EnviarArquivoAsync("a.txt", "33333333333,2,Carlos\r\n"u8.ToArray());

        Assert.Contains("O arquivo a.txt já havia sido recebido com o mesmo conteúdo.", await NavegadorTeste.HtmlAsync(igual), StringComparison.Ordinal);
        Assert.Contains(
            "Já existe um arquivo a.txt com conteúdo diferente aguardando processamento. Renomeie o arquivo ou aguarde.",
            await NavegadorTeste.HtmlAsync(diferente),
            StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(api.InputFolder, "a.txt"), TestContext.Current.CancellationToken));
        Assert.Equal(
            ["resultado=CRIADO", "resultado=IDENTICO", "resultado=CONFLITO"],
            api.LerAuditoria().Select(l => l[(l.LastIndexOf(" | ", StringComparison.Ordinal) + 3)..]));
    }

    [Fact]
    public async Task FR015_arquivos_recebidos_e_dados_internos_nao_sao_expostos()
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;
        using (var envio = await navegador.EnviarArquivoAsync("lista.txt", "22222222222,1,Maria\r\n"u8.ToArray()))
        {
            Assert.Equal(HttpStatusCode.OK, envio.StatusCode);
        }

        foreach (var caminho in new[]
        {
            "/lista.txt", "/input/lista.txt", "/InputFolder/lista.txt", "/database.db", "/dados/database.db", "/Logs/log_recebimento.log",
            "/log_recebimento.log", "/chaves", "/appsettings.json",
        })
        {
            using var resposta = await navegador.GetAsync(caminho);
            Assert.True(
                resposta.StatusCode == HttpStatusCode.NotFound,
                $"{caminho} respondeu {(int)resposta.StatusCode}.");
        }
    }

    [Fact]
    public async Task Upload_gera_span_e_metrica_do_canal_upload_sem_conteudo()
    {
        var (api, navegador) = await AutenticadoAsync();
        await using var _ = api;
        using var __ = navegador;

        using var resposta = await navegador.EnviarArquivoAsync("lista.txt", "22222222222,1,Conteudo Secreto\r\n"u8.ToArray());
        api.ColetarTelemetria();

        var span = Assert.Single(api.Spans.Copia(), s => s.DisplayName == "recebimento.upload");
        Assert.Equal("upload", span.GetTagItem("canal"));
        Assert.Equal("sucesso", span.GetTagItem("resultado"));
        Assert.Null(span.Parent);
        Assert.DoesNotContain(span.TagObjects, t => t.Value?.ToString()?.Contains("Conteudo Secreto", StringComparison.Ordinal) == true);
        Assert.DoesNotContain("Conteudo Secreto", api.Logs.TextoCompleto(), StringComparison.Ordinal);
    }
}
