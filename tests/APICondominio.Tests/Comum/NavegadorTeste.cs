using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace APICondominio.Tests.Comum;

/// <summary>
/// Navegador de teste da interface web: cookies (sessão e antiforgery), sem redirecionamento automático, com o token
/// antiforgery lido da página antes de cada POST, como um formulário real.
/// </summary>
public sealed partial class NavegadorTeste : IDisposable
{
    public const string SenhaInicial = "Inter@2027";

    private readonly HttpClient _cliente;
    private readonly FabricaApi _api;

    public NavegadorTeste(FabricaApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
        Cookies = new CookieContainer();
        _cliente = api.CriarCliente(cookies: Cookies);
    }

    public CookieContainer Cookies { get; }

    public HttpClient Cliente => _cliente;

    public Task<HttpResponseMessage> GetAsync(string caminho) => _cliente.GetAsync(Endereco(caminho));

    /// <summary>Endereço absoluto na porta atual da API (que muda a cada reinício); os cookies valem por domínio.</summary>
    private Uri Endereco(string caminho) => new(_api.BaseHttps, caminho);

    /// <summary>Lê o HTML (decodificado) de uma página.</summary>
    public static async Task<string> HtmlAsync(HttpResponseMessage resposta)
    {
        ArgumentNullException.ThrowIfNull(resposta);
        return WebUtility.HtmlDecode(await resposta.Content.ReadAsStringAsync());
    }

    /// <summary>Token antiforgery do primeiro formulário de <paramref name="pagina"/>.</summary>
    public async Task<string> TokenAsync(string pagina)
    {
        using var resposta = await GetAsync(pagina);
        var html = await resposta.Content.ReadAsStringAsync();
        var achado = TokenRegex().Match(html);
        Assert.True(achado.Success, $"Página {pagina} sem token antiforgery (status {(int)resposta.StatusCode}).");
        return achado.Groups[1].Value;
    }

    /// <summary>POST de formulário; o token vem de <paramref name="paginaToken"/> (padrão: a própria página).</summary>
    public async Task<HttpResponseMessage> PostAsync(
        string caminho, IEnumerable<KeyValuePair<string, string>> campos, bool comToken = true, string? paginaToken = null)
    {
        var valores = campos.ToList();
        if (comToken)
        {
            valores.Add(new("__RequestVerificationToken", await TokenAsync(paginaToken ?? caminho)));
        }

        using var conteudo = new FormUrlEncodedContent(valores);
        return await _cliente.PostAsync(Endereco(caminho), conteudo);
    }

    public async Task<HttpResponseMessage> EntrarAsync(string usuario = "Admin", string senha = SenhaInicial) =>
        await PostAsync("/Login", [new("Usuario", usuario), new("Senha", senha)]);

    public async Task<HttpResponseMessage> TrocarSenhaAsync(string atual, string nova, string? confirmacao = null) =>
        await PostAsync("/TrocarSenha", [new("SenhaAtual", atual), new("NovaSenha", nova), new("Confirmacao", confirmacao ?? nova)]);

    /// <summary>Entra com a senha inicial e troca para <paramref name="nova"/> (fluxo do primeiro acesso).</summary>
    public async Task PrimeiroAcessoAsync(string nova = "Nova@Senha123")
    {
        using var login = await EntrarAsync();
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        using var troca = await TrocarSenhaAsync(SenhaInicial, nova);
        Assert.Equal(HttpStatusCode.Redirect, troca.StatusCode);
        Assert.Equal("/", troca.Headers.Location?.OriginalString);
    }

    /// <summary>Upload pelo formulário de <c>/</c>. <paramref name="nome"/> nulo = nenhum arquivo selecionado.</summary>
    public async Task<HttpResponseMessage> EnviarArquivoAsync(
        string? nome, byte[]? conteudo, bool comToken = true, string paginaToken = "/")
    {
        using var formulario = new MultipartFormDataContent();
        if (nome is not null)
        {
            var parte = new ByteArrayContent(conteudo ?? []);
            parte.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            formulario.Add(parte, "Arquivo", nome);
        }

        if (comToken)
        {
            formulario.Add(new StringContent(await TokenAsync(paginaToken)), "__RequestVerificationToken");
        }

        return await _cliente.PostAsync(Endereco("/"), formulario);
    }

    public void Dispose() => _cliente.Dispose();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();
}
