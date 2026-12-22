using System.Security.Cryptography;
using System.Text;
using APICondominio.Configuracao;
using APICondominio.Telemetria;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>Desfecho de uma tentativa de token (<see cref="LimitadorTentativasToken.Tentar"/>).</summary>
internal enum TentativaToken
{
    /// <summary>Token correto e origem livre.</summary>
    Aceita,

    /// <summary>Token incorreto; a falha contou para a origem.</summary>
    Recusada,

    /// <summary>Token incorreto; esta falha iniciou o bloqueio da origem.</summary>
    RecusadaComBloqueio,

    /// <summary>Origem bloqueada: o token não foi conferido.</summary>
    OrigemBloqueada,
}

/// <summary>
/// Limite de tentativas com token inválido por origem (FR-002a, research R-08), em memória: na falha número
/// <c>Protecao:TentativasTokenInvalido</c> dentro de <c>Protecao:JanelaMinutos</c>, a origem fica bloqueada por
/// <c>Protecao:BloqueioMinutos</c>. A memória tem teto (<c>Protecao:MaxOrigensMonitoradas</c>): ao atingi-lo, as entradas
/// mais antigas sem bloqueio ativo são descartadas; uma limpeza periódica remove as expiradas. Os logs usam
/// <c>origem_hash</c> (12 hex do SHA-256 do IP), nunca o IP em claro, que fica só na auditoria local.
/// </summary>
internal sealed partial class LimitadorTentativasToken(
    IOptions<ProtecaoOptions> opcoes, TimeProvider relogio, ILogger<LimitadorTentativasToken> logger)
{
    private static readonly TimeSpan IntervaloLimpeza = TimeSpan.FromMinutes(1);

    private readonly Dictionary<string, Origem> _origens = new(StringComparer.Ordinal);
    private readonly Lock _trava = new();
    private DateTimeOffset _ultimaLimpeza = DateTimeOffset.MinValue;
    private int _bloqueadas;

    private TimeSpan Janela => TimeSpan.FromMinutes(opcoes.Value.JanelaMinutos);

    private TimeSpan DuracaoBloqueio => TimeSpan.FromMinutes(opcoes.Value.BloqueioMinutos);

    /// <summary>Quantas origens estão em memória (para testes e diagnóstico).</summary>
    public int OrigensMonitoradas
    {
        get
        {
            lock (_trava)
            {
                return _origens.Count;
            }
        }
    }

    public bool Monitorada(string ip)
    {
        lock (_trava)
        {
            return _origens.ContainsKey(ip);
        }
    }

    /// <summary>Indica se a origem está bloqueada agora e quanto falta para o fim do bloqueio.</summary>
    public bool EstaBloqueada(string ip, out TimeSpan restante)
    {
        var agora = relogio.GetUtcNow();
        lock (_trava)
        {
            LimparSeDevido(agora);
            restante = TimeSpan.Zero;
            if (!_origens.TryGetValue(ip, out var origem) || origem.BloqueadaAte is not { } ate)
            {
                return false;
            }

            if (ate > agora)
            {
                restante = ate - agora;
                return true;
            }

            EncerrarBloqueio(ip, origem);
            return false;
        }
    }

    /// <summary>
    /// Uma tentativa de token, atômica por origem (FR-002a, T119): confere o bloqueio, valida o token e registra a falha sob a
    /// mesma trava. Requisições simultâneas, mesmo as abertas antes do bloqueio, nunca passam de
    /// <c>Protecao:TentativasTokenInvalido</c> validações com falha; depois disso o token nem é conferido. A validação é um
    /// SHA-256 curto, sem E/S, então a trava é rápida.
    /// </summary>
    public TentativaToken Tentar(string ip, Func<bool> tokenValido, out TimeSpan restante)
    {
        ArgumentNullException.ThrowIfNull(tokenValido);
        lock (_trava)
        {
            if (EstaBloqueada(ip, out restante))
            {
                return TentativaToken.OrigemBloqueada;
            }

            if (tokenValido())
            {
                return TentativaToken.Aceita;
            }

            return RegistrarFalha(ip) ? TentativaToken.RecusadaComBloqueio : TentativaToken.Recusada;
        }
    }

    /// <summary>Registra uma falha de token da origem; pode iniciar o bloqueio (devolve <c>true</c> quando inicia).</summary>
    public bool RegistrarFalha(string ip)
    {
        var agora = relogio.GetUtcNow();
        lock (_trava)
        {
            LimparSeDevido(agora);
            if (!_origens.TryGetValue(ip, out var origem))
            {
                if (_origens.Count >= opcoes.Value.MaxOrigensMonitoradas && !LiberarEspaco(agora))
                {
                    LogTetoAtingido(logger, opcoes.Value.MaxOrigensMonitoradas);
                    return false;
                }

                origem = new Origem();
                _origens[ip] = origem;
            }

            origem.UltimaAtividade = agora;
            if (origem.BloqueadaAte is { } ate && ate > agora)
            {
                return false;
            }

            if (origem.BloqueadaAte is not null)
            {
                EncerrarBloqueio(ip, origem);
            }

            while (origem.Falhas.Count > 0 && agora - origem.Falhas.Peek() >= Janela)
            {
                origem.Falhas.Dequeue();
            }

            origem.Falhas.Enqueue(agora);
            if (origem.Falhas.Count >= opcoes.Value.TentativasTokenInvalido)
            {
                origem.Falhas.Clear();
                origem.BloqueadaAte = agora + DuracaoBloqueio;
                _bloqueadas++;
                Instrumentacao.DefinirOrigensBloqueadas(_bloqueadas);
                LogBloqueioIniciado(logger, Hash(ip), opcoes.Value.BloqueioMinutos);
                return true;
            }

            return false;
        }
    }

    /// <summary>Remove origens sem falhas na janela e sem bloqueio ativo (bloqueios vencidos são encerrados).</summary>
    public void Limpar()
    {
        lock (_trava)
        {
            LimparAgora(relogio.GetUtcNow());
        }
    }

    /// <summary><c>origem_hash</c>: 12 primeiros caracteres hexadecimais do SHA-256 do IP.</summary>
    public static string Hash(string ip) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ip)))[..12];

    private void LimparSeDevido(DateTimeOffset agora)
    {
        if (agora - _ultimaLimpeza >= IntervaloLimpeza)
        {
            LimparAgora(agora);
        }
    }

    private void LimparAgora(DateTimeOffset agora)
    {
        _ultimaLimpeza = agora;
        foreach (var (ip, origem) in _origens.ToList())
        {
            if (origem.BloqueadaAte is { } ate)
            {
                if (ate > agora)
                {
                    continue;
                }

                EncerrarBloqueio(ip, origem);
            }

            while (origem.Falhas.Count > 0 && agora - origem.Falhas.Peek() >= Janela)
            {
                origem.Falhas.Dequeue();
            }

            if (origem.Falhas.Count == 0)
            {
                _origens.Remove(ip);
            }
        }
    }

    /// <summary>Teto atingido: descarta a entrada mais antiga sem bloqueio ativo. Falso se todas estiverem bloqueadas.</summary>
    private bool LiberarEspaco(DateTimeOffset agora)
    {
        LimparAgora(agora);
        if (_origens.Count < opcoes.Value.MaxOrigensMonitoradas)
        {
            return true;
        }

        var maisAntiga = _origens
            .Where(o => o.Value.BloqueadaAte is not { } ate || ate <= agora)
            .OrderBy(o => o.Value.UltimaAtividade)
            .Select(o => o.Key)
            .FirstOrDefault();
        if (maisAntiga is null)
        {
            return false;
        }

        _origens.Remove(maisAntiga);
        return true;
    }

    private void EncerrarBloqueio(string ip, Origem origem)
    {
        origem.BloqueadaAte = null;
        _bloqueadas = Math.Max(0, _bloqueadas - 1);
        Instrumentacao.DefinirOrigensBloqueadas(_bloqueadas);
        LogBloqueioEncerrado(logger, Hash(ip));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Origem {OrigemHash} bloqueada por {Minutos} min após excesso de tokens inválidos.")]
    private static partial void LogBloqueioIniciado(ILogger logger, string origemHash, int minutos);

    [LoggerMessage(Level = LogLevel.Information, Message = "Bloqueio da origem {OrigemHash} encerrado.")]
    private static partial void LogBloqueioEncerrado(ILogger logger, string origemHash);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Limite de {Maximo} origens monitoradas atingido com todas bloqueadas; nova origem não monitorada.")]
    private static partial void LogTetoAtingido(ILogger logger, int maximo);

    private sealed class Origem
    {
        public Queue<DateTimeOffset> Falhas { get; } = new();

        public DateTimeOffset? BloqueadaAte { get; set; }

        public DateTimeOffset UltimaAtividade { get; set; }
    }
}
