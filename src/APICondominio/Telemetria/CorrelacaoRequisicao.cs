using System.Diagnostics;

namespace APICondominio.Telemetria;

/// <summary>
/// Correlação mostrada ao cliente: o TraceId do span raiz do recebimento (research R-04, T120). Esse span não é filho do
/// trace da instrumentação ASP.NET Core, então o valor fica na requisição para os tratadores globais de exceção
/// (<c>500 ERRO_INTERNO</c> e <c>/Erro</c>), que rodam depois de o span terminar.
/// </summary>
internal static class CorrelacaoRequisicao
{
    private static readonly object Chave = new();

    /// <summary>Guarda na requisição o TraceId de <paramref name="raiz"/> (ou um identificador novo, sem rastreamento) e o devolve.</summary>
    public static string Definir(HttpContext contexto, Activity? raiz)
    {
        var correlacao = raiz?.TraceId.ToHexString() ?? Guid.NewGuid().ToString("N");
        contexto.Items[Chave] = correlacao;
        return correlacao;
    }

    /// <summary>Correlação do recebimento; fora dele, o trace corrente da requisição.</summary>
    public static string Obter(HttpContext contexto) =>
        contexto.Items.TryGetValue(Chave, out var valor) && valor is string correlacao
            ? correlacao
            : Activity.Current?.TraceId.ToHexString() ?? contexto.TraceIdentifier;
}
