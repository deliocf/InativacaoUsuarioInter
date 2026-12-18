namespace APICondominio.Configuracao;

/// <summary>
/// Fontes de configuração da APICondominio (research R-02, contracts/configuracao.md §1), nesta ordem (a última vence):
/// <c>appsettings.json</c> → <c>appsettings.{Ambiente}.json</c> (as duas já vêm do host padrão) → arquivo externo opcional
/// (<c>APICONDOMINIO_CONFIG</c> ou <c>%ProgramData%\APICondominio\appsettings.Local.json</c>, fora da pasta publicada) →
/// variáveis de ambiente com prefixo <c>APICONDOMINIO_</c> (<c>__</c> como separador).
/// </summary>
public static class FontesConfiguracao
{
    public const string VariavelArquivo = "APICONDOMINIO_CONFIG";
    public const string PrefixoVariaveis = "APICONDOMINIO_";
    public const string NomeArquivoLocal = "appsettings.Local.json";

    /// <summary>Caminho do arquivo externo: <c>APICONDOMINIO_CONFIG</c> ou o padrão em <c>%ProgramData%</c>.</summary>
    public static string CaminhoArquivoExterno(Func<string, string?>? lerVariavel = null)
    {
        var configurado = (lerVariavel ?? Environment.GetEnvironmentVariable)(VariavelArquivo);
        return string.IsNullOrWhiteSpace(configurado)
            ? Path.Combine(ArmazenamentoOptions.DiretorioPadrao, NomeArquivoLocal)
            : Path.GetFullPath(configurado);
    }

    /// <summary>Acrescenta o arquivo externo e as variáveis <c>APICONDOMINIO_*</c> depois das fontes já presentes.</summary>
    public static IConfigurationBuilder AdicionarFontesApiCondominio(
        this IConfigurationBuilder construtor, Func<string, string?>? lerVariavel = null)
    {
        ArgumentNullException.ThrowIfNull(construtor);
        construtor.AddJsonFile(CaminhoArquivoExterno(lerVariavel), optional: true, reloadOnChange: false);
        construtor.AddEnvironmentVariables(PrefixoVariaveis);
        return construtor;
    }
}
