using APICondominio.Configuracao;
using APICondominio.Recebimento;
using Microsoft.Extensions.Options;

namespace APICondominio.Tests.Unit;

/// <summary>T026 — comparação do token em tempo constante (RNF-03, research R-04).</summary>
public sealed class VerificadorTokenTests
{
    private const string Esperado = "token-correto-com-mais-de-32-caracteres-abc";

    [Theory]
    [InlineData(Esperado, true)]
    [InlineData("token-correto-com-mais-de-32-caracteres-abd", false)]
    [InlineData("TOKEN-CORRETO-COM-MAIS-DE-32-CARACTERES-ABC", false)]
    [InlineData("curto", false)]
    [InlineData(Esperado + "x", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Compara_o_token_recebido(string? recebido, bool valido) =>
        Assert.Equal(valido, Criar(Esperado).Valido(recebido));

    [Fact]
    public void Sem_token_configurado_nada_eh_valido()
    {
        Assert.False(Criar(null).Valido(""));
        Assert.False(Criar(null).Valido("qualquer"));
    }

    private static VerificadorToken Criar(string? esperado) =>
        new(Options.Create(new AutenticacaoOptions { TokenAcesso = esperado }));
}
