using APICondominio.Recebimento;

namespace APICondominio.Tests.Unit;

/// <summary>T008 — validação do nome e composição da extensão (research R-07, FR-004, FR-006, FR-013).</summary>
public sealed class ValidadorNomeArquivoTests
{
    public static TheoryData<string?> NomesInvalidos => new(
    [
        null!,
        "",
        "   ",
        new string('a', 197) + ".txt",
        "a/b.txt",
        "a\\b.txt",
        "C:x.txt",
        "..\\x.txt",
        "../x.txt",
        "/abs.txt",
        "a*b.txt",
        "a?b.txt",
        "a\"b.txt",
        "a<b.txt",
        "a>b.txt",
        "a|b.txt",
        "a\tb.txt",
        "a\u0001b.txt",
        "a\nb.txt",
        "arquivo.txt.",
        "arquivo.txt ",
        ".oculto.txt",
        ".txt",
        "CON",
        "con.txt",
        "PRN.json",
        "AUX.txt",
        "NUL.txt",
        "COM1.txt",
        "com9.json",
        "LPT1.txt",
        "lpt9.txt",
        "CON .txt",

        // T104: demais nomes reservados do Windows (dígitos sobrescritos e consoles).
        "COM¹.txt",
        "com².json",
        "COM³",
        "LPT¹.txt",
        "lpt².txt",
        "LPT³.json",
        "CONIN$.txt",
        "conout$",
        "CONIN$ .txt",
        "arquivo.tmp",
        "arquivo.TMP",
        "x.apicondominio.tmp",
    ]);

    [Theory]
    [MemberData(nameof(NomesInvalidos))]
    public void Nome_invalido_eh_recusado_com_NOME_INVALIDO_nos_dois_canais(string? nome)
    {
        foreach (var canal in new[] { CanalRecebimento.Integracao, CanalRecebimento.Upload })
        {
            var (valido, final, codigo) = ValidadorNomeArquivo.Validar(nome, canal);

            Assert.False(valido);
            Assert.Null(final);
            Assert.Equal(CodigosRecebimento.NomeInvalido, codigo);
        }
    }

    [Fact]
    public void Nome_com_exatamente_200_caracteres_eh_aceito()
    {
        var nome = new string('a', 196) + ".txt";

        Assert.True(ValidadorNomeArquivo.Validar(nome, CanalRecebimento.Integracao).Valido);
    }

    [Theory]
    [InlineData("movimento_002", "movimento_002.txt")]
    [InlineData("movimento_001.txt", "movimento_001.txt")]
    [InlineData("movimento_003.json", "movimento_003.json")]
    [InlineData("ARQ.TXT", "ARQ.TXT")]
    [InlineData("Lista.Json", "Lista.Json")]
    [InlineData("a..b.txt", "a..b.txt")]
    [InlineData("CONSOLE.txt", "CONSOLE.txt")]
    [InlineData("relatório de saída.txt", "relatório de saída.txt")]
    public void Integracao_aceita_txt_json_e_compoe_txt_quando_sem_extensao(string nome, string esperado)
    {
        var (valido, final, codigo) = ValidadorNomeArquivo.Validar(nome, CanalRecebimento.Integracao);

        Assert.True(valido);
        Assert.Equal(esperado, final);
        Assert.Null(codigo);
    }

    [Theory]
    [InlineData("movimento.2026")]
    [InlineData("a.exe")]
    [InlineData("a.csv")]
    [InlineData("a.txt.bak")]
    public void Integracao_recusa_outra_extensao_com_EXTENSAO_NAO_ACEITA(string nome)
    {
        var (valido, final, codigo) = ValidadorNomeArquivo.Validar(nome, CanalRecebimento.Integracao);

        Assert.False(valido);
        Assert.Null(final);
        Assert.Equal(CodigosRecebimento.ExtensaoNaoAceita, codigo);
    }

    [Theory]
    [InlineData("lista.txt", true)]
    [InlineData("lista.json", true)]
    [InlineData("LISTA.JSON", true)]
    [InlineData("lista", false)]
    [InlineData("lista.exe", false)]
    [InlineData("lista.2026", false)]
    public void Upload_exige_extensao_txt_ou_json(string nome, bool aceito)
    {
        var (valido, final, codigo) = ValidadorNomeArquivo.Validar(nome, CanalRecebimento.Upload);

        Assert.Equal(aceito, valido);
        Assert.Equal(aceito ? nome : null, final);
        Assert.Equal(aceito ? null : CodigosRecebimento.ExtensaoNaoAceita, codigo);
    }
}
