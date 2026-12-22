using System.Diagnostics;
using System.Net;
using APICondominio.Auditoria;
using APICondominio.Configuracao;
using APICondominio.Identidade;
using APICondominio.Recebimento;
using APICondominio.Resiliencia;
using APICondominio.Saude;
using APICondominio.Telemetria;
using APICondominio.Testes;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace APICondominio;

/// <summary>
/// Raiz de composição da APICondominio, compartilhada pelo <c>Program</c> e pelos testes (que sobem a aplicação real em
/// Kestrel). Toda configuração é lida de forma tardia (options), para que as fontes acrescentadas pelos testes valham.
/// </summary>
public static class Aplicacao
{
    /// <summary>Cria a aplicação. <paramref name="ajustar"/> roda antes do registro (os testes trocam relógio e pontos de falha).</summary>
    public static WebApplication Criar(
        string[] args, Action<WebApplicationBuilder>? ajustar = null, string? raizConteudo = null, string? ambiente = null)
    {
        var construtor = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(Aplicacao).Assembly.GetName().Name,
            ContentRootPath = raizConteudo,
            EnvironmentName = ambiente,
        });
        construtor.Configuration.AdicionarFontesApiCondominio();
        ajustar?.Invoke(construtor);
        RegistrarServicos(construtor);

        var app = construtor.Build();
        ConfigurarPipeline(app);
        return app;
    }

    private static void RegistrarServicos(WebApplicationBuilder construtor)
    {
        var servicos = construtor.Services;
        var configuracao = construtor.Configuration;

        // Primeiro: o serviço hospedado do OpenTelemetry inicia antes das etapas de partida, que já abrem spans (identidade.seed).
        AdicionarTelemetria(construtor);

        // Configuração validada na partida (FR-027): inválida impede o início, sem exibir o token.
        Opcoes<InputFolderOptions, ValidadorInputFolder>(servicos, configuracao, InputFolderOptions.Secao);
        Opcoes<AutenticacaoOptions, ValidadorAutenticacao>(servicos, configuracao, AutenticacaoOptions.Secao);
        Opcoes<ArmazenamentoOptions, ValidadorArmazenamento>(servicos, configuracao, ArmazenamentoOptions.Secao);
        Opcoes<RecebimentoOptions, ValidadorRecebimento>(servicos, configuracao, RecebimentoOptions.Secao);
        Opcoes<ProtecaoOptions, ValidadorProtecao>(servicos, configuracao, ProtecaoOptions.Secao);
        Opcoes<RedeOptions, ValidadorRede>(servicos, configuracao, RedeOptions.Secao);
        Opcoes<SessaoOptions, ValidadorSessao>(servicos, configuracao, SessaoOptions.Secao);
        Opcoes<SenhaOptions, ValidadorSenha>(servicos, configuracao, SenhaOptions.Secao);
        Opcoes<ResilienciaDestinoOptions, ValidadorResilienciaDestino>(servicos, configuracao, ResilienciaDestinoOptions.Secao);
        Opcoes<SaudeOptions, ValidadorSaude>(servicos, configuracao, SaudeOptions.Secao);
        Opcoes<DesligamentoOptions, ValidadorDesligamento>(servicos, configuracao, DesligamentoOptions.Secao);

        // Parada graciosa (T132). O host lê este prazo ao ser construído, antes da validação da partida: por isso a chave é lida
        // direto da configuração, e um valor fora da regra é recusado logo depois, com a mensagem da chave.
        servicos.AddOptions<HostOptions>().Configure<IConfiguration>((h, c) => h.ShutdownTimeout = TimeSpan.FromSeconds(
            c.GetValue($"{DesligamentoOptions.Secao}:{nameof(DesligamentoOptions.TimeoutSegundos)}", new DesligamentoOptions().TimeoutSegundos)));
        servicos.AddOptions<TelemetriaOptions>().Bind(configuracao.GetSection(TelemetriaOptions.Secao));

        // Caminhos aceitam variáveis de ambiente (%ProgramData%, %TEMP%), expandidas antes da validação.
        servicos.PostConfigure<InputFolderOptions>(o => o.Path = Expandir(o.Path));
        servicos.PostConfigure<ArmazenamentoOptions>(o => o.DiretorioDados = Expandir(o.DiretorioDados));

        // Limites de corpo (R-05): a aplicação responde 413 antes do IIS (que responderia 404.13).
        servicos.AddOptions<KestrelServerOptions>().Configure<IOptions<RecebimentoOptions>>(
            (k, r) => k.Limits.MaxRequestBodySize = r.Value.LimiteRequisicao);
        servicos.AddOptions<IISServerOptions>().Configure<IOptions<RecebimentoOptions>>(
            (i, r) => i.MaxRequestBodySize = r.Value.LimiteRequisicao);
        servicos.AddOptions<FormOptions>().Configure<IOptions<RecebimentoOptions>>((f, r) =>
        {
            f.MultipartBodyLengthLimit = r.Value.LimiteRequisicao;
            f.ValueLengthLimit = (int)Math.Min(int.MaxValue, r.Value.LimiteRequisicao);
        });

        // X-Forwarded-For só de proxies listados em Rede:ProxiesConfiaveis; sem a lista, o cabeçalho é ignorado (R-08).
        // Atenção: com KnownProxies e KnownIPNetworks vazios o middleware confia em QUALQUER origem; por isso, sem a
        // lista, os cabeçalhos encaminhados são desligados (ForwardedHeaders.None), e não só as listas esvaziadas.
        servicos.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<RedeOptions>>((f, r) =>
        {
            f.ForwardedHeaders = r.Value.ProxiesConfiaveis.Count == 0
                ? ForwardedHeaders.None
                : ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            f.ForwardLimit = 1;
            f.KnownIPNetworks.Clear();
            f.KnownProxies.Clear();
            foreach (var proxy in r.Value.ProxiesConfiaveis)
            {
                f.KnownProxies.Add(IPAddress.Parse(proxy));
            }
        });

        servicos.AddHsts(o =>
        {
            o.MaxAge = TimeSpan.FromDays(365);
            o.ExcludedHosts.Clear();
        });

        servicos.TryAddSingleton(TimeProvider.System);
        servicos.TryAddSingleton<IPontoFalhaApi, PontoFalhaApiNulo>();
        servicos.AddSingleton<PipelineDestino>();
        servicos.AddSingleton<IGravadorDestino, GravadorDestino>();
        servicos.AddSingleton<IEscritorAuditoria, EscritorAuditoria>();
        servicos.AddSingleton<LimitadorConcorrencia>();
        servicos.AddSingleton<VerificadorToken>();
        servicos.AddSingleton<LimitadorTentativasToken>();
        servicos.AddSingleton<VerificadorDestino>();
        servicos.AddSingleton<VerificadorDados>();
        servicos.AddScoped<VerificadorSaude>();
        servicos.AddHostedService<InicializacaoAplicacao>();
        servicos.AddSingleton<LimpezaTemporarios>();
        servicos.AddHostedService(sp => sp.GetRequiredService<LimpezaTemporarios>());

        // Só para os testes do serviço Inter (T034): nunca registrado fora do ambiente Testing.
        if (construtor.Environment.IsEnvironment(AmbienteTestes))
        {
            servicos.AddSingleton<InjetorRespostasTeste>();
            servicos.AddSingleton<IInjetorRespostasTeste>(sp => sp.GetRequiredService<InjetorRespostasTeste>());
        }

        // Interface web (US4/US5): Identity + Razor Pages, todas autenticadas exceto /Login e /Erro (contracts/interface-web.md).
        servicos.AdicionarIdentidade();
        servicos.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(
            o => o.TextEncoderSettings = new System.Text.Encodings.Web.TextEncoderSettings(System.Text.Unicode.UnicodeRanges.All));
        servicos.AddRazorPages(o =>
        {
            o.Conventions.AuthorizeFolder("/");
            o.Conventions.AllowAnonymousToPage("/Login");
            o.Conventions.AllowAnonymousToPage("/Erro");
            o.Conventions.ConfigureFilter(new FiltroTrocaSenhaObrigatoria());
        });
    }

    /// <summary>Ambiente dos testes automatizados (único em que o injetor de respostas existe).</summary>
    public const string AmbienteTestes = "Testing";

    private static void ConfigurarPipeline(WebApplication app)
    {
        app.UseForwardedHeaders();
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }

        app.UseWhen(EhApi, ramo => ramo.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandler = ResponderErroApiAsync }));
        if (app.Environment.IsEnvironment(AmbienteTestes))
        {
            var injetor = app.Services.GetRequiredService<InjetorRespostasTeste>();
            app.UseWhen(
                c => c.Request.Path.StartsWithSegments(EndpointArquivos.Rota, StringComparison.OrdinalIgnoreCase),
                ramo => ramo.Use(proximo => contexto => injetor.ProcessarAsync(contexto, proximo)));
        }

        // Páginas: erro genérico com correlação e redirecionamento a HTTPS (a integração responde HTTPS_OBRIGATORIO).
        app.UseWhen(c => !EhApi(c), ramo =>
        {
            ramo.UseExceptionHandler("/Erro");
            ramo.UseHttpsRedirection();

            // Todo formulário das páginas tem prazo de leitura, inclusive o anônimo de /Login (T123). Na integração, o prazo
            // começa no endpoint, depois de obtida a vaga.
            ramo.Use((contexto, proximo) =>
            {
                if (HttpMethods.IsPost(contexto.Request.Method))
                {
                    CorpoComPrazo.Aplicar(contexto);
                }

                return proximo(contexto);
            });
        });
        app.UseStaticFiles();
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapearSaude();
        app.MapearArquivos();
        app.MapRazorPages();
    }

    /// <summary>Rotas da integração (<c>/api/*</c>), que respondem sempre no JSON do contrato.</summary>
    internal static bool EhApi(HttpContext contexto) => contexto.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);

    /// <summary>Falha não tratada em <c>/api/*</c>: 500 <c>FALHA/ERRO_INTERNO</c>, sem detalhe de exceção.</summary>
    private static async Task ResponderErroApiAsync(HttpContext contexto)
    {
        contexto.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await contexto.Response.WriteAsJsonAsync(
            RespostaRecebimento.Criar(ResultadoRecebimento.Falha, CodigosRecebimento.ErroInterno, null, CorrelacaoRequisicao.Obter(contexto)),
            RespostaRecebimento.Json,
            contentType: "application/json; charset=utf-8");
    }

    private static string? Expandir(string? caminho) =>
        string.IsNullOrWhiteSpace(caminho) ? caminho : Environment.ExpandEnvironmentVariables(caminho);

    private static void Opcoes<TOpcoes, TValidador>(IServiceCollection servicos, IConfiguration configuracao, string secao)
        where TOpcoes : class
        where TValidador : class, IValidateOptions<TOpcoes>
    {
        servicos.AddOptions<TOpcoes>().Bind(configuracao.GetSection(secao)).ValidateOnStart();
        servicos.AddSingleton<IValidateOptions<TOpcoes>, TValidador>();
    }

    /// <summary>
    /// OpenTelemetry (Princípio IV): fonte <c>APICondominio</c>, instrumentação ASP.NET Core e logs; exportação OTLP só
    /// com <c>Telemetria:OtlpEndpoint</c>.
    /// </summary>
    private static void AdicionarTelemetria(WebApplicationBuilder construtor)
    {
        var endpoint = construtor.Configuration[$"{TelemetriaOptions.Secao}:{nameof(TelemetriaOptions.OtlpEndpoint)}"];
        var exportar = Uri.TryCreate(endpoint, UriKind.Absolute, out var uri);
        construtor.Services.AddOpenTelemetry()
            .WithTracing(t =>
            {
                t.AddSource(Instrumentacao.Nome).AddAspNetCoreInstrumentation();
                if (exportar)
                {
                    t.AddOtlpExporter(o => o.Endpoint = uri!);
                }
            })
            .WithMetrics(m =>
            {
                m.AddMeter(Instrumentacao.Nome);
                if (exportar)
                {
                    m.AddOtlpExporter(o => o.Endpoint = uri!);
                }
            });
        construtor.Logging.AddOpenTelemetry(l =>
        {
            l.IncludeFormattedMessage = true;
            l.IncludeScopes = true;
            if (exportar)
            {
                l.AddOtlpExporter(o => o.Endpoint = uri!);
            }
        });
    }
}
