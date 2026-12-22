using System.Globalization;
using System.Net;
using Microsoft.Extensions.Options;

namespace APICondominio.Configuracao;

// Validadores executados na partida (ValidateOnStart, FR-027). As mensagens citam a chave e a regra e nunca
// exibem o valor de Autenticacao:TokenAcesso (FR-029, SC-007).

/// <summary>Ambientes em que o token curto e o <c>http://localhost</c> são aceitos.</summary>
internal static class AmbientesTeste
{
    public static bool Permissivo(IHostEnvironment ambiente) =>
        ambiente.IsDevelopment() || ambiente.IsEnvironment("Testing");
}

/// <summary>Pasta publicada da aplicação: content root e, se houver, web root (FR-015, FR-016, FR-027).</summary>
internal static class PastaPublicada
{
    public static bool Contem(IHostEnvironment ambiente, string caminho) =>
        (!string.IsNullOrWhiteSpace(ambiente.ContentRootPath) && ValidadorArmazenamento.Contido(caminho, ambiente.ContentRootPath))
        || (ambiente is IWebHostEnvironment web && !string.IsNullOrWhiteSpace(web.WebRootPath)
            && ValidadorArmazenamento.Contido(caminho, web.WebRootPath));
}

/// <summary>
/// <c>InputFolder:*</c>: caminho absoluto e fora da pasta publicada. A existência da pasta é conferida em
/// <see cref="InicializacaoAplicacao"/>: a validação de options é síncrona e não aceita prazo (T124, Princípio II).
/// </summary>
internal sealed class ValidadorInputFolder(IHostEnvironment ambiente) : IValidateOptions<InputFolderOptions>
{
    public ValidateOptionsResult Validate(string? name, InputFolderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.Path))
        {
            return ValidateOptionsResult.Fail("InputFolder:Path é obrigatório (pasta de entrada do Condomínio).");
        }

        if (!Path.IsPathFullyQualified(options.Path))
        {
            return ValidateOptionsResult.Fail("InputFolder:Path deve ser um caminho absoluto.");
        }

        if (PastaPublicada.Contem(ambiente, options.Path))
        {
            // Os arquivos recebidos nunca podem ser servidos pela web (FR-015, FR-027, T081).
            return ValidateOptionsResult.Fail("InputFolder:Path não pode ficar dentro da pasta publicada da aplicação (site ou wwwroot).");
        }

        return ValidateOptionsResult.Success;
    }
}

/// <summary><c>Autenticacao:TokenAcesso</c>: obrigatório; 32 ou mais caracteres fora de Development/Testing.</summary>
internal sealed class ValidadorAutenticacao(IHostEnvironment ambiente) : IValidateOptions<AutenticacaoOptions>
{
    public const int TamanhoMinimoToken = 32;

    public ValidateOptionsResult Validate(string? name, AutenticacaoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (string.IsNullOrWhiteSpace(options.TokenAcesso))
        {
            return ValidateOptionsResult.Fail("Autenticacao:TokenAcesso é obrigatório.");
        }

        if (!AmbientesTeste.Permissivo(ambiente) && options.TokenAcesso.Length < TamanhoMinimoToken)
        {
            return ValidateOptionsResult.Fail(string.Create(
                CultureInfo.InvariantCulture,
                $"Autenticacao:TokenAcesso deve ter pelo menos {TamanhoMinimoToken} caracteres."));
        }

        return ValidateOptionsResult.Success;
    }
}

/// <summary>
/// <c>Armazenamento:*</c>: diretório absoluto, fora da pasta publicada e sem contenção com <c>InputFolder:Path</c> em
/// nenhum sentido; busy_timeout na faixa.
/// </summary>
internal sealed class ValidadorArmazenamento(IOptions<InputFolderOptions> entrada, IHostEnvironment ambiente)
    : IValidateOptions<ArmazenamentoOptions>
{
    public ValidateOptionsResult Validate(string? name, ArmazenamentoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.DiretorioDados) && !Path.IsPathFullyQualified(options.DiretorioDados))
        {
            falhas.Add("Armazenamento:DiretorioDados deve ser um caminho absoluto.");
        }
        else if (PastaPublicada.Contem(ambiente, options.DiretorioEfetivo))
        {
            // Base de usuários, chaves e auditoria nunca podem ser servidas pela web (FR-015, FR-016, T081).
            falhas.Add("Armazenamento:DiretorioDados não pode ficar dentro da pasta publicada da aplicação (site ou wwwroot).");
        }
        else if (entrada.Value.Path is { } pastaEntrada && Path.IsPathFullyQualified(pastaEntrada))
        {
            if (Contido(options.DiretorioEfetivo, pastaEntrada))
            {
                falhas.Add("Armazenamento:DiretorioDados não pode ficar dentro de InputFolder:Path.");
            }
            else if (Contido(pastaEntrada, options.DiretorioEfetivo))
            {
                // A auditoria (DiretorioDados\Logs) fica fora de InputFolder:Path (FR-031, T081).
                falhas.Add("InputFolder:Path não pode ficar dentro de Armazenamento:DiretorioDados.");
            }
        }

        ValidarFaixas(options, falhas);
        return Faixas.Resultado(falhas);
    }

    /// <summary>Faixas numéricas, conferidas também pelo comando de recuperação, que não constrói o servidor (T131).</summary>
    internal static void ValidarFaixas(ArmazenamentoOptions options, List<string> falhas)
    {
        Faixas.Validar(options.SqliteBusyTimeoutMs, 100, 60_000, "Armazenamento:SqliteBusyTimeoutMs", falhas);
        Faixas.Validar(options.TimeoutMigracaoSegundos, 1, 600, "Armazenamento:TimeoutMigracaoSegundos", falhas);
        Faixas.Validar(options.TimeoutAuditoriaSegundos, 1, 60, "Armazenamento:TimeoutAuditoriaSegundos", falhas);
        Faixas.Validar(options.FilaMaximaAuditoria, 1, 10_000, "Armazenamento:FilaMaximaAuditoria", falhas);
        Faixas.Validar(options.MaxAcessosBase, 1, 256, "Armazenamento:MaxAcessosBase", falhas);
        Faixas.Validar(options.FilaMaximaBase, 0, 10_000, "Armazenamento:FilaMaximaBase", falhas);
    }

    /// <summary>Indica se <paramref name="caminho"/> é <paramref name="raiz"/> ou fica dentro dela.</summary>
    internal static bool Contido(string caminho, string raiz)
    {
        var c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(caminho));
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raiz));
        var comparacao = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(c, r, comparacao) || c.StartsWith(r + Path.DirectorySeparatorChar, comparacao);
    }
}

/// <summary>Faixas de <c>Recebimento:*</c>.</summary>
internal sealed class ValidadorRecebimento : IValidateOptions<RecebimentoOptions>
{
    public ValidateOptionsResult Validate(string? name, RecebimentoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        // O web.config não limita o corpo (maxAllowedContentLength no máximo do IIS): o 413 é sempre da aplicação, com
        // auditoria, para qualquer valor desta faixa (R-05, T098).
        Faixas.Validar(options.TamanhoMaximoBytes, 1024, 16 * 1_048_576, "Recebimento:TamanhoMaximoBytes", falhas);
        Faixas.Validar(options.MaxConcorrencia, 1, 256, "Recebimento:MaxConcorrencia", falhas);
        Faixas.Validar(options.FilaMaxima, 0, 1024, "Recebimento:FilaMaxima", falhas);
        Faixas.Validar(options.LimpezaIntervaloMinutos, 5, 1440, "Recebimento:LimpezaIntervaloMinutos", falhas);
        Faixas.Validar(options.IdadeMinimaTemporarioMinutos, 5, 1440, "Recebimento:IdadeMinimaTemporarioMinutos", falhas);
        Faixas.Validar(options.RetryAfterSobrecargaSegundos, 1, 300, "Recebimento:RetryAfterSobrecargaSegundos", falhas);
        Faixas.Validar(options.TimeoutRecepcaoSegundos, 1, 300, "Recebimento:TimeoutRecepcaoSegundos", falhas);
        return Faixas.Resultado(falhas);
    }
}

/// <summary>Faixas de <c>Protecao:*</c>.</summary>
internal sealed class ValidadorProtecao : IValidateOptions<ProtecaoOptions>
{
    public ValidateOptionsResult Validate(string? name, ProtecaoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        Faixas.Validar(options.TentativasTokenInvalido, 1, 100, "Protecao:TentativasTokenInvalido", falhas);
        Faixas.Validar(options.JanelaMinutos, 1, 1440, "Protecao:JanelaMinutos", falhas);
        Faixas.Validar(options.BloqueioMinutos, 1, 1440, "Protecao:BloqueioMinutos", falhas);
        Faixas.Validar(options.MaxOrigensMonitoradas, 100, 1_000_000, "Protecao:MaxOrigensMonitoradas", falhas);
        return Faixas.Resultado(falhas);
    }
}

/// <summary><c>Rede:ProxiesConfiaveis</c>: cada item precisa ser um endereço IP.</summary>
internal sealed class ValidadorRede : IValidateOptions<RedeOptions>
{
    public ValidateOptionsResult Validate(string? name, RedeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = options.ProxiesConfiaveis
            .Where(p => !IPAddress.TryParse(p, out _))
            .Select(p => $"Rede:ProxiesConfiaveis contém um valor que não é endereço IP: '{p}'.")
            .ToList();
        return Faixas.Resultado(falhas);
    }
}

/// <summary><c>Sessao:*</c> e <c>Senha:*</c>.</summary>
internal sealed class ValidadorSessao : IValidateOptions<SessaoOptions>
{
    public ValidateOptionsResult Validate(string? name, SessaoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        Faixas.Validar(options.ExpiracaoMinutos, 5, 480, "Sessao:ExpiracaoMinutos", falhas);
        return Faixas.Resultado(falhas);
    }
}

/// <summary><c>Senha:*</c>: tamanho mínimo 8 ou mais; bloqueio positivo.</summary>
internal sealed class ValidadorSenha : IValidateOptions<SenhaOptions>
{
    public ValidateOptionsResult Validate(string? name, SenhaOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        Faixas.Validar(options.TamanhoMinimo, 8, 128, "Senha:TamanhoMinimo", falhas);
        Faixas.Validar(options.BloqueioTentativas, 1, 100, "Senha:BloqueioTentativas", falhas);
        Faixas.Validar(options.BloqueioMinutos, 1, 1440, "Senha:BloqueioMinutos", falhas);
        return Faixas.Resultado(falhas);
    }
}

/// <summary><c>Resiliencia:Destino:*</c>.</summary>
internal sealed class ValidadorResilienciaDestino : IValidateOptions<ResilienciaDestinoOptions>
{
    public ValidateOptionsResult Validate(string? name, ResilienciaDestinoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        const string prefixo = "Resiliencia:Destino:";
        var falhas = new List<string>();
        Faixas.Validar(options.MaxTentativas, 0, 10, prefixo + "MaxTentativas", falhas);
        Faixas.Validar(options.AtrasoBaseMs, 1, 60_000, prefixo + "AtrasoBaseMs", falhas);
        if (options.AtrasoMaximoMs < options.AtrasoBaseMs)
        {
            falhas.Add($"{prefixo}AtrasoMaximoMs deve ser maior ou igual a {prefixo}AtrasoBaseMs.");
        }

        Faixas.Validar(options.TimeoutOperacaoSegundos, 1, 300, prefixo + "TimeoutOperacaoSegundos", falhas);
        Faixas.Validar(options.Circuito.TaxaFalha, 0.1, 1.0, prefixo + "Circuito:TaxaFalha", falhas);
        Faixas.Validar(options.Circuito.JanelaSegundos, 1, 600, prefixo + "Circuito:JanelaSegundos", falhas);
        Faixas.Validar(options.Circuito.MinimoChamadas, 2, 100, prefixo + "Circuito:MinimoChamadas", falhas);
        Faixas.Validar(options.Circuito.PausaSegundos, 1, 3600, prefixo + "Circuito:PausaSegundos", falhas);
        return Faixas.Resultado(falhas);
    }
}

/// <summary>Faixa de <c>Saude:TimeoutSegundos</c>.</summary>
internal sealed class ValidadorSaude : IValidateOptions<SaudeOptions>
{
    public ValidateOptionsResult Validate(string? name, SaudeOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        Faixas.Validar(options.TimeoutSegundos, 1, 60, "Saude:TimeoutSegundos", falhas);
        return Faixas.Resultado(falhas);
    }
}

/// <summary>
/// <c>Desligamento:TimeoutSegundos</c> (T132): cobre pelo menos um recebimento inteiro, para que parar a aplicação não corte um
/// envio saudável. O máximo fica abaixo do maior <c>shutdownTimeLimit</c> aceito pelo módulo do IIS (600 s).
/// </summary>
internal sealed class ValidadorDesligamento(
    IOptions<RecebimentoOptions> recebimento, IOptions<ResilienciaDestinoOptions> destino, IOptions<ArmazenamentoOptions> armazenamento)
    : IValidateOptions<DesligamentoOptions>
{
    public ValidateOptionsResult Validate(string? name, DesligamentoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        Faixas.Validar(options.TimeoutSegundos, 1, 590, "Desligamento:TimeoutSegundos", falhas);
        try
        {
            var minimo = recebimento.Value.TimeoutRecepcaoSegundos + destino.Value.TimeoutOperacaoSegundos
                + armazenamento.Value.TimeoutAuditoriaSegundos;
            if (options.TimeoutSegundos < minimo)
            {
                falhas.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Desligamento:TimeoutSegundos deve ser pelo menos {minimo} (valor informado: {options.TimeoutSegundos}): a soma de Recebimento:TimeoutRecepcaoSegundos, Resiliencia:Destino:TimeoutOperacaoSegundos e Armazenamento:TimeoutAuditoriaSegundos."));
            }
        }
        catch (OptionsValidationException)
        {
            // A seção inválida é informada pelo próprio validador, na mesma partida.
        }

        return Faixas.Resultado(falhas);
    }
}

/// <summary>Utilitário de faixas, com mensagens que citam a chave e a faixa.</summary>
internal static class Faixas
{
    public static void Validar(double valor, double minimo, double maximo, string chave, List<string> falhas)
    {
        if (valor < minimo || valor > maximo)
        {
            falhas.Add(string.Create(
                CultureInfo.InvariantCulture, $"{chave} deve estar entre {minimo} e {maximo} (valor informado: {valor})."));
        }
    }

    public static ValidateOptionsResult Resultado(List<string> falhas) =>
        falhas.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(falhas);
}
