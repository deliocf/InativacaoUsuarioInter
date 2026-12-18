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

/// <summary><c>InputFolder:*</c>: caminho absoluto; ausente só é aceito com <c>CriarSeAusente=true</c>.</summary>
internal sealed class ValidadorInputFolder : IValidateOptions<InputFolderOptions>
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

        if (!options.CriarSeAusente && !Directory.Exists(options.Path))
        {
            return ValidateOptionsResult.Fail(
                "InputFolder:Path não existe. Crie a pasta ou defina InputFolder:CriarSeAusente=true.");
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

/// <summary><c>Armazenamento:*</c>: diretório absoluto, fora de <c>InputFolder:Path</c>; busy_timeout na faixa.</summary>
internal sealed class ValidadorArmazenamento(IOptions<InputFolderOptions> entrada) : IValidateOptions<ArmazenamentoOptions>
{
    public ValidateOptionsResult Validate(string? name, ArmazenamentoOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var falhas = new List<string>();
        if (!string.IsNullOrWhiteSpace(options.DiretorioDados) && !Path.IsPathFullyQualified(options.DiretorioDados))
        {
            falhas.Add("Armazenamento:DiretorioDados deve ser um caminho absoluto.");
        }
        else if (entrada.Value.Path is { } pastaEntrada
            && Path.IsPathFullyQualified(pastaEntrada)
            && Contido(options.DiretorioEfetivo, pastaEntrada))
        {
            falhas.Add("Armazenamento:DiretorioDados não pode ficar dentro de InputFolder:Path.");
        }

        Faixas.Validar(options.SqliteBusyTimeoutMs, 100, 60_000, "Armazenamento:SqliteBusyTimeoutMs", falhas);
        return Faixas.Resultado(falhas);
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
        Faixas.Validar(options.TamanhoMaximoBytes, 1024, 16 * 1_048_576, "Recebimento:TamanhoMaximoBytes", falhas);
        Faixas.Validar(options.MaxConcorrencia, 1, 256, "Recebimento:MaxConcorrencia", falhas);
        Faixas.Validar(options.FilaMaxima, 0, 1024, "Recebimento:FilaMaxima", falhas);
        Faixas.Validar(options.LimpezaIntervaloMinutos, 5, 1440, "Recebimento:LimpezaIntervaloMinutos", falhas);
        Faixas.Validar(options.IdadeMinimaTemporarioMinutos, 5, 1440, "Recebimento:IdadeMinimaTemporarioMinutos", falhas);
        Faixas.Validar(options.RetryAfterSobrecargaSegundos, 1, 300, "Recebimento:RetryAfterSobrecargaSegundos", falhas);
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
