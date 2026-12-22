using OpenTelemetry.Metrics;

namespace APICondominio.Tests.Comum;

/// <summary>Leitura das métricas coletadas por <see cref="FabricaApi"/>: um dicionário de tags por ponto.</summary>
internal static class MetricasTeste
{
    public static List<Dictionary<string, string?>> Pontos(FabricaApi api, string nome)
    {
        ArgumentNullException.ThrowIfNull(api);
        var pontos = new List<Dictionary<string, string?>>();
        foreach (var metrica in api.Metricas.Copia().Where(m => m.Name == nome))
        {
            foreach (ref readonly var ponto in metrica.GetMetricPoints())
            {
                var tags = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var tag in ponto.Tags)
                {
                    tags[tag.Key] = tag.Value?.ToString();
                }

                pontos.Add(tags);
            }
        }

        return pontos;
    }

    /// <summary>Indica se a métrica tem um ponto com <paramref name="canal"/> e <paramref name="resultado"/>.</summary>
    public static bool Tem(FabricaApi api, string nome, string canal, string resultado) =>
        Pontos(api, nome).Any(p => p.GetValueOrDefault("canal") == canal && p.GetValueOrDefault("resultado") == resultado);
}
