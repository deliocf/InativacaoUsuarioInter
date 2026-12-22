namespace APICondominio.Recebimento;

/// <summary>
/// Validação do nome do arquivo e composição da extensão (research R-07, FR-004, FR-006, FR-013). As regras não
/// dependem do sistema operacional: separadores e caracteres proibidos no Windows são recusados também no Linux.
/// </summary>
public static class ValidadorNomeArquivo
{
    public const int TamanhoMaximo = 200;

    private static readonly char[] Proibidos = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    private static readonly HashSet<string> Reservados = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",

        // Também reservados pelo Windows (T104): dígitos sobrescritos e os consoles.
        "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³", "CONIN$", "CONOUT$",
    };

    /// <summary>
    /// Valida <paramref name="nome"/>. Sucesso devolve o nome final (integração sem extensão → <c>.txt</c>); recusa
    /// devolve <c>NOME_INVALIDO</c> ou <c>EXTENSAO_NAO_ACEITA</c>.
    /// </summary>
    public static (bool Valido, string? NomeFinal, string? Codigo) Validar(string? nome, CanalRecebimento canal)
    {
        if (nome is null || !NomeSeguro(nome))
        {
            return (false, null, CodigosRecebimento.NomeInvalido);
        }

        var extensao = Path.GetExtension(nome);
        if (string.Equals(extensao, ".tmp", StringComparison.OrdinalIgnoreCase))
        {
            return (false, null, CodigosRecebimento.NomeInvalido);
        }

        if (string.Equals(extensao, ".txt", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extensao, ".json", StringComparison.OrdinalIgnoreCase))
        {
            return (true, nome, null);
        }

        if (extensao.Length == 0 && canal == CanalRecebimento.Integracao)
        {
            return (true, nome + ".txt", null);
        }

        return (false, null, CodigosRecebimento.ExtensaoNaoAceita);
    }

    private static bool NomeSeguro(string nome)
    {
        if (string.IsNullOrWhiteSpace(nome) || nome.Length > TamanhoMaximo)
        {
            return false;
        }

        if (nome.IndexOfAny(Proibidos) >= 0
            || nome.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || nome.Any(char.IsControl)
            || !string.Equals(Path.GetFileName(nome), nome, StringComparison.Ordinal))
        {
            return false;
        }

        if (nome[0] == '.' || nome[^1] is '.' or ' ')
        {
            return false;
        }

        var ponto = nome.IndexOf('.', StringComparison.Ordinal);
        var basico = (ponto < 0 ? nome : nome[..ponto]).TrimEnd(' ');
        return !Reservados.Contains(basico);
    }
}
