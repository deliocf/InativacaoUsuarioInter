using InativacaoUsuarioInter.Service.Configuracao;
using Microsoft.Extensions.Options;

namespace InativacaoUsuarioInter.Service.Replicacao;

/// <summary>
/// Agenda de reenvio à APICondominio (feature 003, research R-10, contracts/entrega-inter.md "Tratamento das respostas"),
/// só em memória: reiniciar o serviço zera a agenda e toda pendência é tentada no primeiro ciclo.
/// <list type="bullet">
/// <item>400/413/conteúdo inválido: o arquivo volta a ser elegível depois de <c>APICondominio:IntervaloReenvioDefinitivoMinutos</c>;
/// os demais não são afetados.</item>
/// <item>429: o arquivo volta depois do <c>Retry-After</c> (sem o cabeçalho, <c>APICondominio:EsperaPadrao429Minutos</c>).</item>
/// <item>401: a fila inteira fica suspensa pelo mesmo intervalo; depois, só a primeira entrega elegível é tentada, como
/// sonda; quando a sonda é aceita, as demais voltam no mesmo ciclo.</item>
/// </list>
/// Usa o relógio de domínio (<see cref="TimeProvider"/>), simulado nos testes.
/// </summary>
public sealed class AgendaReenvio(IOptions<APICondominioOptions> opcoes, TimeProvider relogio)
{
    private readonly Dictionary<(string Hash, string Nome), DateTimeOffset> _proximaTentativa = [];
    private readonly Lock _trava = new();
    private DateTimeOffset? _suspensaAte;
    private (string Hash, string Nome)? _sonda;

    private TimeSpan Intervalo => TimeSpan.FromMinutes(opcoes.Value.IntervaloReenvioDefinitivoMinutos);

    /// <summary>Indica se a fila está suspensa por um 401 (ainda esperando ou esperando a sonda).</summary>
    public bool DependenciaSuspensa
    {
        get
        {
            lock (_trava)
            {
                return _suspensaAte is not null;
            }
        }
    }

    /// <summary>
    /// Indica se a entrega pode ser tentada agora. Com a fila suspensa e o prazo vencido, a primeira entrega elegível
    /// consultada vira a sonda; as demais esperam o resultado dela.
    /// </summary>
    public bool Elegivel(string hash, string nomeOutput)
    {
        var agora = relogio.GetUtcNow();
        var chave = (hash, nomeOutput);
        lock (_trava)
        {
            if (_proximaTentativa.TryGetValue(chave, out var proxima) && proxima > agora)
            {
                return false;
            }

            if (_suspensaAte is not { } ate)
            {
                return true;
            }

            if (ate > agora)
            {
                return false;
            }

            _sonda ??= chave;
            return _sonda == chave;
        }
    }

    /// <summary>Indica se a entrega é a sonda da fila suspensa.</summary>
    public bool EhSonda(string hash, string nomeOutput)
    {
        lock (_trava)
        {
            return _sonda == (hash, nomeOutput);
        }
    }

    /// <summary>400/413/conteúdo inválido: este arquivo só volta depois do intervalo de reenvio.</summary>
    public void RegistrarRecusa(string hash, string nomeOutput)
    {
        lock (_trava)
        {
            _proximaTentativa[(hash, nomeOutput)] = relogio.GetUtcNow() + Intervalo;
        }
    }

    /// <summary>429: este arquivo só volta depois de <paramref name="retryAfter"/> (ou da espera padrão).</summary>
    public void RegistrarAdiamento(string hash, string nomeOutput, TimeSpan? retryAfter)
    {
        var espera = retryAfter is { } valor && valor > TimeSpan.Zero ? valor : TimeSpan.FromMinutes(opcoes.Value.EsperaPadrao429Minutos);
        lock (_trava)
        {
            _proximaTentativa[(hash, nomeOutput)] = relogio.GetUtcNow() + espera;
        }
    }

    /// <summary>Entregue: o arquivo sai da agenda.</summary>
    public void RegistrarSucesso(string hash, string nomeOutput)
    {
        lock (_trava)
        {
            _proximaTentativa.Remove((hash, nomeOutput));
        }
    }

    /// <summary>401: suspende a fila inteira pelo intervalo de reenvio; depois, uma sonda.</summary>
    public void SuspenderDependencia()
    {
        lock (_trava)
        {
            _suspensaAte = relogio.GetUtcNow() + Intervalo;
            _sonda = null;
        }
    }

    /// <summary>A API aceitou o token de novo (a sonda não recebeu 401): todas as entregas voltam a ser elegíveis.</summary>
    public void LiberarDependencia()
    {
        lock (_trava)
        {
            _suspensaAte = null;
            _sonda = null;
        }
    }
}
