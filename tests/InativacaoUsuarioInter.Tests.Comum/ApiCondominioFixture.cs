using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using APICondominio;
using APICondominio.Auditoria;
using APICondominio.Testes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace InativacaoUsuarioInter.Tests.Comum;

/// <summary>
/// T035 — APICondominio real em Kestrel para os testes do serviço Inter (research R-14): ambiente <c>Testing</c> (com o
/// <see cref="IInjetorRespostasTeste"/>), loopback, token de teste e <c>InputFolder</c> configurável (padrão: pasta
/// temporária própria, separada de <c>RaizCondominio</c>). A API só aceita HTTPS, então a fixture usa um certificado
/// autoassinado gerado em memória; o serviço o aceita pela impressão digital em
/// <c>APICondominio:CertificadoTesteThumbprint</c>, chave lida só no ambiente <c>Testing</c> (<see cref="AmbienteTeste.UsarApi"/>).
/// <see cref="PararAsync"/>/<see cref="IniciarAsync(CancellationToken)"/> reiniciam a API na mesma porta.
/// </summary>
public sealed class ApiCondominioFixture : IAsyncDisposable
{
    public const string TokenTeste = "token-de-teste-do-Inter-para-a-API-0123456789";

    private static readonly Lazy<X509Certificate2> Certificado = new(CriarCertificado);
    private readonly Dictionary<string, string?> _configuracao;
    private WebApplication? _app;
    private int _porta;

    private ApiCondominioFixture(string? inputFolder, IReadOnlyDictionary<string, string?>? configuracao)
    {
        Raiz = Path.Combine(Path.GetTempPath(), "apicondominio-inter", Guid.NewGuid().ToString("N")[..12]);
        InputFolder = inputFolder ?? Path.Combine(Raiz, "input");
        DiretorioDados = Path.Combine(Raiz, "dados");
        Directory.CreateDirectory(Raiz);
        _configuracao = new Dictionary<string, string?>(configuracao ?? new Dictionary<string, string?>(), StringComparer.OrdinalIgnoreCase);
    }

    public string Raiz { get; }

    public string InputFolder { get; }

    public string DiretorioDados { get; }

    public string Token => TokenTeste;

    /// <summary>Endereço base (<c>https://127.0.0.1:porta</c>), estável entre reinícios.</summary>
    public Uri BaseUrl => new(FormattableString.Invariant($"https://127.0.0.1:{_porta}"));

    public int Porta => _porta;

    /// <summary>Impressão digital SHA-1 do certificado de teste.</summary>
    public static string Thumbprint => Certificado.Value.GetCertHashString();

    public IInjetorRespostasTeste Injetor =>
        (_app ?? throw new InvalidOperationException("API parada.")).Services.GetRequiredService<IInjetorRespostasTeste>();

    public string CaminhoAuditoria => Path.Combine(DiretorioDados, "Logs", EscritorAuditoria.NomeArquivo);

    /// <summary>Cria e inicia a API. <paramref name="configuracao"/> vence as demais fontes (ex.: <c>Recebimento:TamanhoMaximoBytes</c>).</summary>
    public static async Task<ApiCondominioFixture> IniciarAsync(
        string? inputFolder = null, IReadOnlyDictionary<string, string?>? configuracao = null, CancellationToken cancelamento = default)
    {
        var fixture = new ApiCondominioFixture(inputFolder, configuracao);
        try
        {
            await fixture.IniciarAsync(cancelamento);
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    /// <summary>(Re)inicia a API; depois da primeira partida, sempre na mesma porta.</summary>
    public async Task IniciarAsync(CancellationToken cancelamento = default)
    {
        if (_app is not null)
        {
            return;
        }

        var configuracao = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["InputFolder:Path"] = InputFolder,
            ["InputFolder:CriarSeAusente"] = "true",
            ["Armazenamento:DiretorioDados"] = DiretorioDados,
            ["Autenticacao:TokenAcesso"] = TokenTeste,
            ["Telemetria:OtlpEndpoint"] = string.Empty,
            ["Resiliencia:Destino:AtrasoBaseMs"] = "20",
            ["Resiliencia:Destino:AtrasoMaximoMs"] = "50",
            ["Resiliencia:Destino:Circuito:PausaSegundos"] = "3",
        };
        foreach (var (chave, valor) in _configuracao)
        {
            configuracao[chave] = valor;
        }

        var app = Aplicacao.Criar(
            [],
            construtor =>
            {
                construtor.Configuration.AddInMemoryCollection(configuracao);
                construtor.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, _porta, l => l.UseHttps(Certificado.Value)));
                construtor.Logging.ClearProviders();
            },
            raizConteudo: Path.Combine(RaizRepositorio(), "src", "APICondominio"),
            ambiente: Aplicacao.AmbienteTestes);
        try
        {
            await app.StartAsync(cancelamento);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        _app = app;
        _porta = new Uri(app.Urls.Single()).Port;
    }

    /// <summary>Altera uma chave de configuração da API; vale a partir da próxima partida (<see cref="IniciarAsync(CancellationToken)"/>).</summary>
    public void Reconfigurar(string chave, string? valor) => _configuracao[chave] = valor;

    public async Task PararAsync()
    {
        if (_app is { } app)
        {
            _app = null;
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>Linhas de <c>log_recebimento.log</c>, lidas compartilhando escrita.</summary>
    public string[] LerAuditoria()
    {
        if (!File.Exists(CaminhoAuditoria))
        {
            return [];
        }

        using var leitor = new StreamReader(
            new FileStream(CaminhoAuditoria, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.UTF8);
        var linhas = new List<string>();
        while (leitor.ReadLine() is { } linha)
        {
            linhas.Add(linha);
        }

        return [.. linhas];
    }

    /// <summary>Nomes dos arquivos no <c>InputFolder</c>, ordenados.</summary>
    public string[] ArquivosEntrada() =>
        Directory.Exists(InputFolder)
            ? [.. Directory.GetFiles(InputFolder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)]
            : [];

    public async ValueTask DisposeAsync()
    {
        await PararAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Raiz, recursive: true);
        }
        catch (IOException)
        {
            // Melhor esforço: diretório temporário.
        }
        catch (UnauthorizedAccessException)
        {
            // Melhor esforço: ACL alterada pelo teste.
        }
    }

    private static string RaizRepositorio()
    {
        var diretorio = new DirectoryInfo(AppContext.BaseDirectory);
        while (diretorio is not null && !File.Exists(Path.Combine(diretorio.FullName, "global.json")))
        {
            diretorio = diretorio.Parent;
        }

        return diretorio?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }

    private static X509Certificate2 CriarCertificado()
    {
        using var rsa = RSA.Create(2048);
        var pedido = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var nomes = new SubjectAlternativeNameBuilder();
        nomes.AddDnsName("localhost");
        nomes.AddIpAddress(IPAddress.Loopback);
        pedido.CertificateExtensions.Add(nomes.Build());
        pedido.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
        using var certificado = pedido.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return X509CertificateLoader.LoadPkcs12(certificado.Export(X509ContentType.Pfx), password: null);
    }
}
