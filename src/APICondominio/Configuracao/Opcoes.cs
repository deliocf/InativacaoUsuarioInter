namespace APICondominio.Configuracao;

// Classes de options só com binding e padrões (specs/003-api-condominio/contracts/configuracao.md §1).
// A validação fica em Validadores.cs. Nenhum timeout ou intervalo é fixo no código (constituição, Restrições Técnicas).

/// <summary>Seção <c>InputFolder</c>: pasta de entrada do Condomínio, onde os arquivos recebidos são gravados.</summary>
public sealed class InputFolderOptions
{
    public const string Secao = "InputFolder";

    public string? Path { get; set; }

    /// <summary>Cria a pasta na partida quando ausente; com <c>false</c> (padrão), pasta ausente impede a partida.</summary>
    public bool CriarSeAusente { get; set; }
}

/// <summary>Seção <c>Autenticacao</c>. O token nunca aparece em <see cref="ToString"/>, logs ou mensagens.</summary>
public sealed class AutenticacaoOptions
{
    public const string Secao = "Autenticacao";

    public string? TokenAcesso { get; set; }

    public override string ToString() => "TokenAcesso=***";
}

/// <summary>Seção <c>Armazenamento</c>: base de usuários, auditoria e chaves, fora da pasta publicada.</summary>
public sealed class ArmazenamentoOptions
{
    public const string Secao = "Armazenamento";

    /// <summary>Vazio = <c>%ProgramData%\APICondominio</c>.</summary>
    public string? DiretorioDados { get; set; }

    /// <summary>Prazo de cada acesso à base de usuários, bloqueada (T128) ou num volume parado (T134); data-model §1.2.</summary>
    public int SqliteBusyTimeoutMs { get; set; } = 5000;

    /// <summary>Prazo da preparação da base na partida: espera por outra partida, migrações e usuário inicial (T127).</summary>
    public int TimeoutMigracaoSegundos { get; set; } = 60;

    /// <summary>Prazo de uma linha de auditoria, somando a espera na fila e a gravação (T129).</summary>
    public int TimeoutAuditoriaSegundos { get; set; } = 5;

    /// <summary>Máximo de linhas de auditoria esperando a gravação em andamento (T129, Princípio VI).</summary>
    public int FilaMaximaAuditoria { get; set; } = 1024;

    /// <summary>Máximo de acessos simultâneos à base de usuários, inclusive os presos num volume parado (T134, Princípio VI).</summary>
    public int MaxAcessosBase { get; set; } = 16;

    /// <summary>Máximo de acessos à base esperando uma vaga (T134).</summary>
    public int FilaMaximaBase { get; set; } = 256;

    public static string DiretorioPadrao => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "APICondominio");

    /// <summary>Diretório de dados efetivo (configurado ou padrão).</summary>
    public string DiretorioEfetivo => string.IsNullOrWhiteSpace(DiretorioDados) ? DiretorioPadrao : DiretorioDados;

    public string DiretorioLogs => System.IO.Path.Combine(DiretorioEfetivo, "Logs");

    public string CaminhoBase => System.IO.Path.Combine(DiretorioEfetivo, "database.db");

    public string DiretorioChaves => System.IO.Path.Combine(DiretorioEfetivo, "chaves");
}

/// <summary>Seção <c>Recebimento</c>: limites de tamanho, concorrência e manutenção de temporários.</summary>
public sealed class RecebimentoOptions
{
    public const string Secao = "Recebimento";

    public long TamanhoMaximoBytes { get; set; } = 1_048_576;

    public int MaxConcorrencia { get; set; } = 16;

    public int FilaMaxima { get; set; } = 32;

    public int LimpezaIntervaloMinutos { get; set; } = 60;

    public int IdadeMinimaTemporarioMinutos { get; set; } = 60;

    public int RetryAfterSobrecargaSegundos { get; set; } = 5;

    /// <summary>
    /// Prazo da espera por uma vaga e, em separado, da leitura do corpo da requisição (T123); esgotado, 503
    /// <c>SOBRECARGA</c>. Menor que o timeout de envio do Inter (30 s), para que a resposta chegue a ele.
    /// </summary>
    public int TimeoutRecepcaoSegundos { get; set; } = 20;

    /// <summary>Margem para os outros campos e o envelope multipart (research R-05).</summary>
    public const long MargemFormulario = 65_536;

    public long LimiteRequisicao => TamanhoMaximoBytes + MargemFormulario;
}

/// <summary>Seção <c>Protecao</c>: limite de tentativas com token inválido por origem (research R-08).</summary>
public sealed class ProtecaoOptions
{
    public const string Secao = "Protecao";

    public int TentativasTokenInvalido { get; set; } = 5;

    public int JanelaMinutos { get; set; } = 15;

    public int BloqueioMinutos { get; set; } = 15;

    public int MaxOrigensMonitoradas { get; set; } = 10_000;
}

/// <summary>Seção <c>Rede</c>: proxies confiáveis para <c>X-Forwarded-For</c>; vazia = cabeçalho ignorado.</summary>
public sealed class RedeOptions
{
    public const string Secao = "Rede";

    public List<string> ProxiesConfiaveis { get; set; } = [];
}

/// <summary>Seção <c>Sessao</c>: cookie da interface web.</summary>
public sealed class SessaoOptions
{
    public const string Secao = "Sessao";

    public int ExpiracaoMinutos { get; set; } = 30;
}

/// <summary>Seção <c>Senha</c>: política e bloqueio de login (research R-03).</summary>
public sealed class SenhaOptions
{
    public const string Secao = "Senha";

    public int TamanhoMinimo { get; set; } = 8;

    public int BloqueioTentativas { get; set; } = 5;

    public int BloqueioMinutos { get; set; } = 15;
}

/// <summary>Parâmetros do circuit breaker do destino (mesmo formato do serviço).</summary>
public sealed class CircuitoOptions
{
    public double TaxaFalha { get; set; } = 0.5;

    public int JanelaSegundos { get; set; } = 30;

    public int MinimoChamadas { get; set; } = 3;

    public int PausaSegundos { get; set; } = 60;
}

/// <summary>Seção <c>Resiliencia:Destino</c>: pipeline Polly da gravação na pasta de destino (research R-06).</summary>
public sealed class ResilienciaDestinoOptions
{
    public const string Secao = "Resiliencia:Destino";

    public int MaxTentativas { get; set; } = 3;

    public int AtrasoBaseMs { get; set; } = 200;

    public int AtrasoMaximoMs { get; set; } = 2000;

    public int TimeoutOperacaoSegundos { get; set; } = 30;

    public CircuitoOptions Circuito { get; set; } = new();
}

/// <summary>Seção <c>Saude</c>: verificações de saúde do destino (research R-12, T118).</summary>
public sealed class SaudeOptions
{
    public const string Secao = "Saude";

    /// <summary>Prazo da consulta a <c>InputFolder:Path</c>; esgotado, o destino é informado como indisponível.</summary>
    public int TimeoutSegundos { get; set; } = 5;
}

/// <summary>Seção <c>Desligamento</c>: parada graciosa (constituição, Restrições Técnicas; T132).</summary>
public sealed class DesligamentoOptions
{
    public const string Secao = "Desligamento";

    /// <summary>
    /// Prazo para concluir as requisições em andamento quando a aplicação para; o que passar dele é abandonado. No IIS, o
    /// <c>shutdownTimeLimit</c> do <c>web.config</c> precisa ser maior, senão o módulo encerra o processo antes.
    /// </summary>
    public int TimeoutSegundos { get; set; } = 60;
}

/// <summary>Seção <c>Telemetria</c>: vazio = sem exportação (a instrumentação existe sempre).</summary>
public sealed class TelemetriaOptions
{
    public const string Secao = "Telemetria";

    public string? OtlpEndpoint { get; set; }
}
