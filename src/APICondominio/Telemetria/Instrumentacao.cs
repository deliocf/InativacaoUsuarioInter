using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace APICondominio.Telemetria;

/// <summary>
/// Fonte de rastreamento e medidor OpenTelemetry da APICondominio (Princípio IV, research R-12). Nenhum atributo,
/// tag ou valor contém conteúdo de arquivo, token, senha ou IP de origem (SC-007).
/// </summary>
internal static class Instrumentacao
{
    public const string Nome = "APICondominio";

    /// <summary>Valor do atributo de domínio <c>instancia</c> (Princípio IV): a APICondominio tem uma única instância.</summary>
    public const string Instancia = "apicondominio";

    public static readonly ActivitySource Fonte = new(Nome);

    public static readonly Meter Medidor = new(Nome);

    public static readonly Counter<long> Recebimentos =
        Medidor.CreateCounter<long>("recebimentos", description: "Recebimentos por canal e resultado.");

    public static readonly Histogram<double> DuracaoRecebimento =
        Medidor.CreateHistogram<double>("recebimento.duracao", "ms", "Duração de um recebimento.");

    public static readonly Counter<long> Retentativas =
        Medidor.CreateCounter<long>("retentativas", description: "Retentativas por dependência.");

    /// <summary>Estado dos circuitos por dependência: 0=Fechado, 1=Aberto, 2=MeioAberto.</summary>
    public static readonly ConcurrentDictionary<string, int> Circuitos = new(StringComparer.Ordinal);

    private static long _origensBloqueadas;

    static Instrumentacao()
    {
        Medidor.CreateObservableGauge(
            "origens_bloqueadas",
            () => Interlocked.Read(ref _origensBloqueadas),
            description: "Origens bloqueadas por excesso de tokens inválidos.");
        Medidor.CreateObservableGauge(
            "circuito_estado",
            () => Circuitos.Select(c => new Measurement<int>(c.Value, new KeyValuePair<string, object?>(Atributos.Dependencia, c.Key))),
            description: "0=Fechado, 1=Aberto, 2=MeioAberto.");
    }

    public static void DefinirOrigensBloqueadas(long quantidade) => Interlocked.Exchange(ref _origensBloqueadas, quantidade);

    /// <summary>
    /// Abre um span <b>raiz</b>: o contexto corrente (inclusive o <c>traceparent</c> recebido numa requisição) não vira
    /// pai (research R-12). A mudança de <see cref="Activity.Current"/> fica restrita ao fluxo assíncrono do chamador.
    /// </summary>
    public static Activity? IniciarRaiz(string nome, ActivityKind tipo = ActivityKind.Internal)
    {
        Activity.Current = null;
        return ComInstancia(Fonte.StartActivity(nome, tipo, parentContext: default));
    }

    /// <summary>Abre um span filho do contexto corrente.</summary>
    public static Activity? Iniciar(string nome, ActivityKind tipo = ActivityKind.Internal) => ComInstancia(Fonte.StartActivity(nome, tipo));

    /// <summary>
    /// Registra o desfecho de uma operação (Princípio IV): classe em <c>resultado</c>, detalhe em <c>status_detalhado</c> e
    /// status de erro quando não é sucesso. O detalhe nunca traz mensagem de exceção (pode conter caminho).
    /// </summary>
    public static void Concluir(Activity? atividade, string resultado, string status)
    {
        atividade?.SetTag(Atributos.Resultado, resultado);
        atividade?.SetTag(Atributos.StatusDetalhado, status);
        if (resultado != "sucesso")
        {
            atividade?.SetStatus(ActivityStatusCode.Error, status);
        }
    }

    private static Activity? ComInstancia(Activity? atividade) => atividade?.SetTag(Atributos.Instancia, Instancia);

    /// <summary>Classe exigida pela constituição em <c>resultado</c>: sucesso, transitória ou definitiva.</summary>
    public static string Classe(int statusHttp) => statusHttp switch
    {
        200 or 201 => "sucesso",
        400 or 401 or 413 => "definitiva",
        _ => "transitoria",
    };

    /// <summary>Nomes de atributos de domínio.</summary>
    public static class Atributos
    {
        public const string Canal = "canal";
        public const string Arquivo = "arquivo";
        public const string Resultado = "resultado";
        public const string ChaveIdempotencia = "idempotency_key";
        public const string StatusHttp = "http.response.status_code";
        public const string StatusDetalhado = "status_detalhado";
        public const string Dependencia = "dependencia";
        public const string ArquivosRemovidos = "arquivos_removidos";
        public const string Tentativa = "tentativa";
        public const string Instancia = "instancia";
    }
}
