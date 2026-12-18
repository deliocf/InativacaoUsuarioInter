namespace InativacaoUsuarioInter.Service.Replicacao;

/// <summary>
/// Endereços da APICondominio derivados de <c>APICondominio:BaseUrl</c> (specs/003-api-condominio/contracts/entrega-inter.md,
/// tabela "Endereço"): o POST vai para <c>{prefixo}/api/arquivos</c> e a sonda de saúde para <c>{prefixo}/saude</c>. Uma
/// <c>BaseUrl</c> que já termina em <c>/api/arquivos</c> é usada como está.
/// </summary>
public sealed class EnderecoApiCondominio
{
    private const string RotaEnvio = "/api/arquivos";
    private const string RotaSaude = "/saude";

    private EnderecoApiCondominio(Uri envio, Uri saude)
    {
        Envio = envio;
        Saude = saude;
    }

    /// <summary>Endereço do <c>POST</c> de arquivos.</summary>
    public Uri Envio { get; }

    /// <summary>Endereço da sonda de saúde (<c>GET</c>, 200 = disponível).</summary>
    public Uri Saude { get; }

    /// <summary>
    /// Interpreta <paramref name="baseUrl"/>. <c>http</c> só é aceito para <c>localhost</c> (ou loopback) e quando
    /// <paramref name="permitirHttpLocal"/> (ambientes Development/Testing). A mensagem de erro nunca contém o valor.
    /// </summary>
    public static bool TentarCriar(string? baseUrl, bool permitirHttpLocal, out EnderecoApiCondominio? endereco, out string? erro)
    {
        endereco = null;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            erro = "APICondominio:BaseUrl é obrigatória para a instância Inter.";
            return false;
        }

        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
        {
            erro = "APICondominio:BaseUrl deve ser uma URL absoluta (ex.: https://api.condominio.com.br).";
            return false;
        }

        var https = uri.Scheme == Uri.UriSchemeHttps;
        var httpLocal = uri.Scheme == Uri.UriSchemeHttp && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
        if (!https && !(httpLocal && permitirHttpLocal))
        {
            erro = "APICondominio:BaseUrl deve usar https (http://localhost só nos ambientes Development e Testing).";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            erro = "APICondominio:BaseUrl não pode conter credenciais, parâmetros de consulta nem fragmento.";
            return false;
        }

        var caminho = uri.AbsolutePath.TrimEnd('/');
        var prefixo = caminho.EndsWith(RotaEnvio, StringComparison.OrdinalIgnoreCase) ? caminho[..^RotaEnvio.Length] : caminho;
        var raiz = uri.GetLeftPart(UriPartial.Authority);
        endereco = new EnderecoApiCondominio(new Uri(raiz + prefixo + RotaEnvio), new Uri(raiz + prefixo + RotaSaude));
        erro = null;
        return true;
    }

    /// <summary>Ambientes em que <c>http://localhost</c> é aceito.</summary>
    public static bool PermiteHttpLocal(string? ambiente) =>
        string.Equals(ambiente, "Development", StringComparison.OrdinalIgnoreCase)
        || string.Equals(ambiente, "Testing", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Envio.ToString();
}
