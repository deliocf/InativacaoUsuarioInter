using System.Text;
using System.Text.Json;
using InativacaoUsuarioInter.Service;
using InativacaoUsuarioInter.Service.Configuracao;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace InativacaoUsuarioInter.Tests.Contract.Configuracao;

/// <summary>T053 — contrato de configuração (contracts/configuracao.md): nomes de chave e exemplo versionado.</summary>
public sealed class ConfiguracaoContratoTests
{
    private static string RaizRepositorio()
    {
        var diretorio = new DirectoryInfo(AppContext.BaseDirectory);
        while (diretorio is not null && !File.Exists(Path.Combine(diretorio.FullName, "global.json")))
        {
            diretorio = diretorio.Parent;
        }

        return diretorio?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }

    private static string Exemplo() => File.ReadAllText(
        Path.Combine(RaizRepositorio(), "src", "InativacaoUsuarioInter.Service", "appsettings.example.json"), Encoding.UTF8);

    [Fact]
    public void Exemplo_versionado_contem_as_chaves_exatas_e_nenhuma_credencial()
    {
        using var documento = JsonDocument.Parse(Exemplo());
        var raiz = documento.RootElement;

        Assert.True(raiz.GetProperty("Settings").TryGetProperty("Instancia", out _));
        Assert.True(raiz.GetProperty("Settings").TryGetProperty("IntervalSeconds", out _));
        Assert.True(raiz.GetProperty("SharePointFolder").TryGetProperty("FolderPathInter", out _));
        Assert.True(raiz.GetProperty("SharePointFolder").TryGetProperty("FolderPathCondominio", out _));
        Assert.True(raiz.GetProperty("ConnectionString").TryGetProperty("WAccess", out var conexao));
        Assert.False(raiz.TryGetProperty("ConnectionStrings", out _));
        Assert.False(raiz.GetProperty("ConnectionString").TryGetProperty("WAccessInter", out _));
        Assert.StartsWith("<", conexao.GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Password=", Exemplo(), StringComparison.OrdinalIgnoreCase);

        // Feature 003 T074: entrega pela APICondominio; FolderPathCondominio só vale na instância Condomínio.
        var api = raiz.GetProperty("APICondominio");
        Assert.Equal("<URL_DA_APICONDOMINIO>", api.GetProperty("BaseUrl").GetString());
        Assert.Equal("<TOKEN>", api.GetProperty("Token").GetString());
        Assert.Equal(60, api.GetProperty("IntervaloReenvioDefinitivoMinutos").GetInt32());
        Assert.Contains("SOMENTE_NA_INSTANCIA_CONDOMINIO", raiz.GetProperty("SharePointFolder").GetProperty("FolderPathCondominio").GetString(), StringComparison.Ordinal);

        // T105: timeout de conexão do cliente api-condominio (contracts/configuracao.md §2).
        Assert.Equal(15, raiz.GetProperty("Resiliencia").GetProperty("Replicacao").GetProperty("TimeoutConexaoSegundos").GetInt32());
    }

    [Fact]
    public void Exemplo_com_placeholders_preenchidos_passa_na_validacao()
    {
        var raiz = Path.Combine(Path.GetTempPath(), "cfg-contrato");
        var json = Exemplo()
            .Replace("<CAMINHO_RAIZ_INTER>", JsonEncodedText.Encode(Path.Combine(raiz, "Inter")).ToString(), StringComparison.Ordinal)
            .Replace("<CAMINHO_RAIZ_CONDOMINIO_SOMENTE_NA_INSTANCIA_CONDOMINIO>", JsonEncodedText.Encode(Path.Combine(raiz, "Condominio")).ToString(), StringComparison.Ordinal)
            .Replace("<CONEXAO_WACCESS_DA_INSTALACAO>", "Server=srv;Database=W_ACCESS;Integrated Security=true", StringComparison.Ordinal)
            .Replace("<URL_DA_APICONDOMINIO>", "https://apicondominio.exemplo", StringComparison.Ordinal)
            .Replace("<TOKEN>", "token-do-exemplo-com-mais-de-32-caracteres", StringComparison.Ordinal);
        using var fluxo = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var configuracao = new ConfigurationBuilder().AddJsonStream(fluxo).Build();

        using var servicos = new ServiceCollection().AddLogging().AdicionarInativacao(configuracao, "Production").BuildServiceProvider();
        var resolvida = servicos.GetRequiredService<ConfiguracaoServico>();

        Assert.Equal(60, resolvida.IntervaloSegundos);
        Assert.Equal(3, resolvida.Resiliencia.WAccess.MaxTentativas);
        Assert.Equal(1000, resolvida.Processamento.MaximoRegistros);
        Assert.EndsWith(Path.Combine("InativacaoUsuarioInter", "Inter"), resolvida.DiretorioEstado, StringComparison.Ordinal);
        var api = servicos.GetRequiredService<Microsoft.Extensions.Options.IOptions<APICondominioOptions>>().Value;
        Assert.Equal(60, api.IntervaloReenvioDefinitivoMinutos);
        Assert.Equal(15, api.EsperaPadrao429Minutos);
        Assert.Empty(Falhas(new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build()
            .AsEnumerable().Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase)));
    }

    private const string TokenSigiloso = "token-sigiloso-da-api-que-nao-pode-vazar";

    private static Dictionary<string, string?> Base(string instancia) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["Settings:Instancia"] = instancia,
        ["Settings:IntervalSeconds"] = "60",
        ["SharePointFolder:FolderPathInter"] = Path.Combine(Path.GetTempPath(), "cfg-api", "Inter"),
        ["SharePointFolder:FolderPathCondominio"] = Path.Combine(Path.GetTempPath(), "cfg-api", "Condominio"),
        ["ConnectionString:WAccess"] = "Server=srv;Database=W_ACCESS;Integrated Security=true",
        ["APICondominio:BaseUrl"] = "https://api.condominio.exemplo",
        ["APICondominio:Token"] = TokenSigiloso,
    };

    /// <summary>Valida todas as seções como na partida; devolve as falhas unidas (vazio = válida).</summary>
    private static string Falhas(Dictionary<string, string?> valores, string ambiente = "Production")
    {
        var configuracao = new ConfigurationBuilder().AddInMemoryCollection(valores).Build();
        using var servicos = new ServiceCollection().AddLogging().AdicionarInativacao(configuracao, ambiente).BuildServiceProvider();
        return string.Join(" | ", ValidacaoPartida.Validar(servicos));
    }

    [Fact]
    public void Inter_exige_BaseUrl_https_e_Token_e_nao_exige_FolderPathCondominio()
    {
        var valores = Base("Inter");
        valores.Remove("SharePointFolder:FolderPathCondominio");
        Assert.Empty(Falhas(valores));

        valores.Remove("APICondominio:BaseUrl");
        valores["APICondominio:Token"] = "  ";
        var falhas = Falhas(valores);
        Assert.Contains("APICondominio:BaseUrl", falhas, StringComparison.Ordinal);
        Assert.Contains("APICondominio:Token", falhas, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("api.condominio.exemplo", "Production")]
    [InlineData("/api/arquivos", "Production")]
    [InlineData("ftp://api.condominio.exemplo", "Production")]
    [InlineData("http://api.condominio.exemplo", "Production")]
    [InlineData("http://api.condominio.exemplo", "Testing")]
    [InlineData("http://localhost:5000", "Production")]
    [InlineData("https://usuario:senha@api.condominio.exemplo", "Production")]
    public void BaseUrl_invalida_eh_rejeitada(string baseUrl, string ambiente)
    {
        var valores = Base("Inter");
        valores["APICondominio:BaseUrl"] = baseUrl;

        var falhas = Falhas(valores, ambiente);

        Assert.Contains("APICondominio:BaseUrl", falhas, StringComparison.Ordinal);
        Assert.DoesNotContain("senha", falhas, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://localhost:5000", "Development")]
    [InlineData("http://localhost:5000", "Testing")]
    [InlineData("http://127.0.0.1:5000", "Testing")]
    [InlineData("https://host/APICondominio/", "Production")]
    public void BaseUrl_valida_eh_aceita(string baseUrl, string ambiente)
    {
        var valores = Base("Inter");
        valores["APICondominio:BaseUrl"] = baseUrl;

        Assert.Empty(Falhas(valores, ambiente));
    }

    [Fact]
    public void Condominio_exige_FolderPathCondominio_e_ignora_APICondominio()
    {
        var valores = Base("Condominio");
        valores.Remove("APICondominio:BaseUrl");
        valores.Remove("APICondominio:Token");
        valores["APICondominio:IntervaloReenvioDefinitivoMinutos"] = "0";
        Assert.Empty(Falhas(valores));

        valores.Remove("SharePointFolder:FolderPathCondominio");
        Assert.Contains("SharePointFolder:FolderPathCondominio", Falhas(valores), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("APICondominio:IntervaloReenvioDefinitivoMinutos", "4", false)]
    [InlineData("APICondominio:IntervaloReenvioDefinitivoMinutos", "5", true)]
    [InlineData("APICondominio:IntervaloReenvioDefinitivoMinutos", "1440", true)]
    [InlineData("APICondominio:IntervaloReenvioDefinitivoMinutos", "1441", false)]
    [InlineData("APICondominio:EsperaPadrao429Minutos", "0", false)]
    [InlineData("APICondominio:EsperaPadrao429Minutos", "1", true)]
    [InlineData("APICondominio:EsperaPadrao429Minutos", "1440", true)]
    [InlineData("APICondominio:EsperaPadrao429Minutos", "1441", false)]
    public void Faixas_do_reenvio(string chave, string valor, bool valido)
    {
        var valores = Base("Inter");
        valores[chave] = valor;

        var falhas = Falhas(valores);

        if (valido)
        {
            Assert.Empty(falhas);
        }
        else
        {
            Assert.Contains(chave, falhas, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Padroes_do_reenvio_sao_60_e_15_minutos_e_ToString_omite_o_token()
    {
        var opcoes = new APICondominioOptions { Token = TokenSigiloso };

        Assert.Equal(60, opcoes.IntervaloReenvioDefinitivoMinutos);
        Assert.Equal(15, opcoes.EsperaPadrao429Minutos);
        Assert.Equal("APICondominio", APICondominioOptions.Secao);
        Assert.DoesNotContain(TokenSigiloso, opcoes.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Mensagens_de_validacao_nunca_contem_o_token()
    {
        var valores = Base("Inter");
        valores["APICondominio:BaseUrl"] = "http://" + TokenSigiloso;
        valores["APICondominio:IntervaloReenvioDefinitivoMinutos"] = "0";

        var falhas = Falhas(valores);

        Assert.NotEmpty(falhas);
        Assert.DoesNotContain(TokenSigiloso, falhas, StringComparison.Ordinal);
    }

    [Fact]
    public void Secao_de_conexao_eh_singular_ConnectionString()
    {
        Assert.Equal("ConnectionString", ConnectionStringOptions.Secao);
        Assert.Equal("Settings", SettingsOptions.Secao);
        Assert.Equal("SharePointFolder", SharePointFolderOptions.Secao);
    }
}
