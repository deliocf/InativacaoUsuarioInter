using System.Collections;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using APICondominio.Auditoria;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace APICondominio.Tests.Comum;

/// <summary>Ajustes de uma instância de teste da APICondominio.</summary>
public sealed class OpcoesFabricaApi
{
    /// <summary>Configuração extra (vence todas as outras fontes).</summary>
    public Dictionary<string, string?> Configuracao { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Usa um <see cref="FakeTimeProvider"/> como relógio de domínio.</summary>
    public bool RelogioSimulado { get; set; }

    /// <summary>Cria <c>InputFolder</c> antes da partida (padrão <c>true</c>).</summary>
    public bool CriarInputFolder { get; set; } = true;

    public string Ambiente { get; set; } = "Testing";

    /// <summary>Serviços registrados antes dos da aplicação (substituem os registrados com <c>TryAdd</c>).</summary>
    public Action<IServiceCollection>? Servicos { get; set; }
}

/// <summary>
/// T007 — APICondominio real em Kestrel (research R-14): HTTPS com certificado autoassinado gerado em memória e HTTP
/// simples (para o teste de <c>HTTPS_OBRIGATORIO</c>), portas livres de loopback, ambiente <c>Testing</c>, pastas
/// temporárias únicas, token fixo de teste, relógio simulado opcional e coletores em memória de spans, métricas e logs.
/// A aplicação é composta por <see cref="Aplicacao.Criar"/>, a mesma raiz usada em produção.
/// </summary>
public sealed class FabricaApi : IAsyncDisposable
{
    public const string TokenTeste = "token-de-teste-APICondominio-0123456789abcdef";

    private static readonly Lazy<X509Certificate2> Certificado = new(CriarCertificado);
    private readonly OpcoesFabricaApi _opcoes;
    private WebApplication? _app;

    private FabricaApi(OpcoesFabricaApi opcoes, string? raiz, string? inputFolder)
    {
        _opcoes = opcoes;
        Raiz = raiz ?? Path.Combine(Path.GetTempPath(), "apicondominio-testes", Guid.NewGuid().ToString("N")[..12]);
        InputFolder = inputFolder ?? Path.Combine(Raiz, "input");
        DiretorioDados = Path.Combine(Raiz, "dados");
        Directory.CreateDirectory(Raiz);
        if (opcoes.CriarInputFolder)
        {
            Directory.CreateDirectory(InputFolder);
        }

        if (opcoes.RelogioSimulado)
        {
            Relogio = new FakeTimeProvider(DateTimeOffset.UtcNow);
        }
    }

    public string Raiz { get; }

    public string InputFolder { get; }

    public string DiretorioDados { get; }

    public string Token => _opcoes.Configuracao.TryGetValue("Autenticacao:TokenAcesso", out var t) && t is not null ? t : TokenTeste;

    public FakeTimeProvider? Relogio { get; }

    public Uri BaseHttps { get; private set; } = null!;

    public Uri BaseHttp { get; private set; } = null!;

    public IServiceProvider Servicos => _app?.Services ?? throw new InvalidOperationException("API parada.");

    public ColecaoSegura<Activity> Spans { get; } = new();

    public ColecaoSegura<Metric> Metricas { get; } = new();

    public ColetorLogsApi Logs { get; } = new();

    public string CaminhoAuditoria => Path.Combine(DiretorioDados, "Logs", EscritorAuditoria.NomeArquivo);

    public static string RaizRepositorio()
    {
        var diretorio = new DirectoryInfo(AppContext.BaseDirectory);
        while (diretorio is not null && !File.Exists(Path.Combine(diretorio.FullName, "global.json")))
        {
            diretorio = diretorio.Parent;
        }

        return diretorio?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }

    /// <summary>Cria e inicia a API. Falha de partida (configuração inválida) propaga a exceção.</summary>
    public static async Task<FabricaApi> IniciarAsync(
        Action<OpcoesFabricaApi>? ajustar = null, string? raiz = null, string? inputFolder = null, CancellationToken cancelamento = default)
    {
        var opcoes = new OpcoesFabricaApi();
        ajustar?.Invoke(opcoes);
        var fabrica = new FabricaApi(opcoes, raiz, inputFolder);
        try
        {
            await fabrica.IniciarAsync(cancelamento);
            return fabrica;
        }
        catch
        {
            await fabrica.DisposeAsync();
            throw;
        }
    }

    /// <summary>(Re)inicia a API sobre as mesmas pastas (reinício do processo).</summary>
    public async Task IniciarAsync(CancellationToken cancelamento = default)
    {
        if (_app is not null)
        {
            return;
        }

        var configuracao = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["InputFolder:Path"] = InputFolder,
            ["Armazenamento:DiretorioDados"] = DiretorioDados,
            ["Autenticacao:TokenAcesso"] = TokenTeste,
            ["Telemetria:OtlpEndpoint"] = string.Empty,
            ["Logging:LogLevel:Default"] = "Information",
            ["Resiliencia:Destino:AtrasoBaseMs"] = "20",
            ["Resiliencia:Destino:AtrasoMaximoMs"] = "50",
        };
        foreach (var (chave, valor) in _opcoes.Configuracao)
        {
            configuracao[chave] = valor;
        }

        var app = Aplicacao.Criar(
            [],
            construtor =>
            {
                construtor.Configuration.AddInMemoryCollection(configuracao);
                construtor.WebHost.ConfigureKestrel(k =>
                {
                    k.Listen(IPAddress.Loopback, 0, l => l.UseHttps(Certificado.Value));
                    k.Listen(IPAddress.Loopback, 0);
                });
                construtor.Logging.ClearProviders().AddProvider(Logs);
                if (Relogio is not null)
                {
                    construtor.Services.AddSingleton<TimeProvider>(Relogio);
                }

                construtor.Services.ConfigureOpenTelemetryTracerProvider(t => t.AddInMemoryExporter(Spans));
                construtor.Services.ConfigureOpenTelemetryMeterProvider(m => m.AddInMemoryExporter(Metricas));
                _opcoes.Servicos?.Invoke(construtor.Services);
            },
            raizConteudo: Path.Combine(RaizRepositorio(), "src", "APICondominio"),
            ambiente: _opcoes.Ambiente);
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
        BaseHttps = new Uri(app.Urls.Single(u => u.StartsWith("https://", StringComparison.Ordinal)));
        BaseHttp = new Uri(app.Urls.Single(u => u.StartsWith("http://", StringComparison.Ordinal)));
    }

    public async Task PararAsync()
    {
        if (_app is { } app)
        {
            _app = null;
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    public T Obter<T>()
        where T : notnull => Servicos.GetRequiredService<T>();

    /// <summary>Cliente HTTPS que confia só no certificado de teste. Sem redirecionamento automático.</summary>
    public HttpClient CriarCliente(bool https = true, CookieContainer? cookies = null)
    {
        var manipulador = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = cookies is not null,
            CookieContainer = cookies ?? new CookieContainer(),
        };
        manipulador.SslOptions.RemoteCertificateValidationCallback = (_, certificado, _, _) =>
            certificado is not null && certificado.GetCertHashString() == Certificado.Value.GetCertHashString();
        return new HttpClient(manipulador) { BaseAddress = https ? BaseHttps : BaseHttp, Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <summary>
    /// Envia o formulário da integração; campo nulo = ausente. <paramref name="ipEncaminhado"/> vai em <c>X-Forwarded-For</c>;
    /// <paramref name="esperarContinue"/> envia <c>Expect: 100-continue</c>.
    /// </summary>
    public async Task<HttpResponseMessage> EnviarAsync(
        string? nome,
        string? dados,
        string? token,
        string? ipEncaminhado = null,
        HttpClient? cliente = null,
        CancellationToken cancelamento = default,
        bool esperarContinue = false)
    {
        using var conteudo = Formulario(nome, dados, token);
        using var requisicao = new HttpRequestMessage(HttpMethod.Post, "/api/arquivos") { Content = conteudo };

        // Como o curl faz em corpos grandes: o servidor pode recusar antes de receber o corpo, sem conexão derrubada no meio do envio.
        requisicao.Headers.ExpectContinue = esperarContinue ? true : null;
        if (ipEncaminhado is not null)
        {
            requisicao.Headers.TryAddWithoutValidation("X-Forwarded-For", ipEncaminhado);
        }

        if (cliente is not null)
        {
            return await cliente.SendAsync(requisicao, cancelamento);
        }

        using var novo = CriarCliente();
        return await novo.SendAsync(requisicao, cancelamento);
    }

    /// <summary>Formulário multipart com <c>StringContent</c> (equivalente a <c>curl --form-string</c>).</summary>
    public static MultipartFormDataContent Formulario(string? nome, string? dados, string? token)
    {
        var conteudo = new MultipartFormDataContent();
        Adicionar(conteudo, "NomeArquivo", nome);
        Adicionar(conteudo, "Dados", dados);
        Adicionar(conteudo, "TokenAcesso", token);
        return conteudo;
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

    /// <summary>Nomes dos arquivos em <c>InputFolder</c>, ordenados.</summary>
    public string[] ArquivosEntrada() =>
        Directory.Exists(InputFolder)
            ? [.. Directory.GetFiles(InputFolder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)]
            : [];

    /// <summary>Descarrega spans e métricas para os coletores em memória.</summary>
    public void ColetarTelemetria()
    {
        _app?.Services.GetService<TracerProvider>()?.ForceFlush();
        _app?.Services.GetService<MeterProvider>()?.ForceFlush();
    }

    public async ValueTask DisposeAsync()
    {
        await PararAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Raiz, recursive: true);
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço: diretório temporário (ACL alterada pelo teste).
        }
    }

    private static void Adicionar(MultipartFormDataContent conteudo, string campo, string? valor)
    {
        if (valor is null)
        {
            return;
        }

        var parte = new StringContent(valor, new UTF8Encoding(false));
        parte.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        conteudo.Add(parte, campo);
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

/// <summary>Coleção com trava, para os exportadores em memória gravarem enquanto os testes leem.</summary>
public sealed class ColecaoSegura<T> : ICollection<T>
{
    private readonly List<T> _itens = [];

    public int Count
    {
        get
        {
            lock (_itens)
            {
                return _itens.Count;
            }
        }
    }

    public bool IsReadOnly => false;

    public void Add(T item)
    {
        lock (_itens)
        {
            _itens.Add(item);
        }
    }

    public void Clear()
    {
        lock (_itens)
        {
            _itens.Clear();
        }
    }

    public bool Contains(T item)
    {
        lock (_itens)
        {
            return _itens.Contains(item);
        }
    }

    public void CopyTo(T[] array, int arrayIndex)
    {
        lock (_itens)
        {
            _itens.CopyTo(array, arrayIndex);
        }
    }

    public bool Remove(T item)
    {
        lock (_itens)
        {
            return _itens.Remove(item);
        }
    }

    public T[] Copia()
    {
        lock (_itens)
        {
            return [.. _itens];
        }
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Copia()).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Provedor de logs em memória (mensagem formatada + estado + exceção) para varredura de dados sensíveis.</summary>
public sealed class ColetorLogsApi : ILoggerProvider
{
    private readonly ColecaoSegura<string> _entradas = new();

    public string[] Entradas => _entradas.Copia();

    public ILogger CreateLogger(string categoryName) => new Registrador(categoryName, _entradas);

    public string TextoCompleto() => string.Join('\n', _entradas.Copia());

    public void Dispose()
    {
    }

    private sealed class Registrador(string categoria, ColecaoSegura<string> destino) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var estado = state is IEnumerable<KeyValuePair<string, object?>> pares
                ? string.Join(';', pares.Select(p => $"{p.Key}={p.Value}"))
                : string.Empty;
            destino.Add($"{logLevel} {categoria} {formatter(state, exception)} {estado} {exception}");
        }
    }
}
