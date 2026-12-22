using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Saude;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace APICondominio.Identidade;

/// <summary>
/// Identity com cookies, base SQLite, política de senha, bloqueio, sessão e Data Protection (T064, research R-03).
/// Tudo lido por options, de forma tardia (as fontes de configuração dos testes valem).
/// </summary>
internal static class ComposicaoIdentidade
{
    public const string NomeCookie = ".APICondominio.Sessao";

    public static void AdicionarIdentidade(this IServiceCollection servicos)
    {
        servicos.AddDbContext<ContextoIdentidade>((sp, opcoes) =>
        {
            var armazenamento = sp.GetRequiredService<IOptions<ArmazenamentoOptions>>().Value;
            ContextoIdentidade.Configurar(opcoes, armazenamento.CaminhoBase, armazenamento.SqliteBusyTimeoutMs, sp.GetRequiredService<IPontoFalhaApi>());
        });

        servicos.AddSingleton<AcessoBase>();
        servicos.AddIdentity<Usuario, IdentityRole>()
            .AddEntityFrameworkStores<ContextoIdentidade>()
            .AddUserStore<RepositorioUsuarios>()
            .AddClaimsPrincipalFactory<FabricaClaims>()
            .AddPasswordValidator<ValidadorSenhaInicial>()
            .AddErrorDescriber<DescritorErrosPortugues>()
            .AddDefaultTokenProviders();
        servicos.AddScoped<IAuthenticationService, AutenticacaoNaPaginaErro>();

        // Política de senha e bloqueio de login (Senha:*): 5 falhas → 15 min, por padrão.
        servicos.AddOptions<IdentityOptions>().Configure<IOptions<SenhaOptions>>((o, s) =>
        {
            o.Password.RequiredLength = s.Value.TamanhoMinimo;
            o.Password.RequireUppercase = true;
            o.Password.RequireLowercase = true;
            o.Password.RequireDigit = true;
            o.Password.RequireNonAlphanumeric = true;
            o.Password.RequiredUniqueChars = 1;
            o.Lockout.AllowedForNewUsers = true;
            o.Lockout.MaxFailedAccessAttempts = s.Value.BloqueioTentativas;
            o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(s.Value.BloqueioMinutos);
            o.User.RequireUniqueEmail = false;
            o.SignIn.RequireConfirmedAccount = false;
        });

        // Carimbo de segurança conferido a cada requisição: troca de senha e restauração da base derrubam sessões na hora.
        servicos.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);

        // Cookie de sessão (contracts/interface-web.md, "Sessão").
        servicos.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<IOptions<SessaoOptions>>((c, s) =>
            {
                c.Cookie.Name = NomeCookie;
                c.Cookie.HttpOnly = true;
                c.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                c.Cookie.SameSite = SameSiteMode.Strict;
                c.ExpireTimeSpan = TimeSpan.FromMinutes(s.Value.ExpiracaoMinutos);
                c.SlidingExpiration = true;
                c.LoginPath = "/Login";
                c.LogoutPath = "/Sair";
                c.AccessDeniedPath = "/Login";
            });

        servicos.AddAntiforgery(a =>
        {
            a.Cookie.Name = ".APICondominio.Antiforgery";
            a.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            a.Cookie.SameSite = SameSiteMode.Strict;
        });

        // Chaves em <DiretorioDados>\chaves (sessões sobrevivem a reciclagens), protegidas com DPAPI da máquina no Windows.
        servicos.AddDataProtection().SetApplicationName("APICondominio");
        servicos.AddOptions<KeyManagementOptions>().Configure<IOptions<ArmazenamentoOptions>, ILoggerFactory>((k, a, registro) =>
        {
            k.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(a.Value.DiretorioChaves), registro);
            if (OperatingSystem.IsWindows())
            {
                k.XmlEncryptor = new DpapiXmlEncryptor(protectToLocalMachine: true, registro);
            }
        });

        servicos.AddSingleton<IEtapaPartida, SeedUsuarioInicial>();
        servicos.AddScoped<VerificacaoBaseUsuarios>();
        servicos.AddScoped<IVerificacaoSaudeAdicional>(sp => sp.GetRequiredService<VerificacaoBaseUsuarios>());
    }
}
