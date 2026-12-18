using System.Security.Cryptography;
using System.Text;
using APICondominio.Configuracao;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>
/// Compara o <c>TokenAcesso</c> recebido com <c>Autenticacao:TokenAcesso</c> em tempo constante (RNF-03, research R-04):
/// <see cref="CryptographicOperations.FixedTimeEquals"/> sobre o SHA-256 dos bytes UTF-8 dos dois tokens. Os resumos têm o
/// mesmo tamanho, então a comparação não vaza nem o conteúdo nem o comprimento. Token nulo ou vazio é sempre inválido.
/// </summary>
internal sealed class VerificadorToken(IOptions<AutenticacaoOptions> opcoes)
{
    private readonly byte[]? _esperado = string.IsNullOrEmpty(opcoes.Value.TokenAcesso)
        ? null
        : SHA256.HashData(Encoding.UTF8.GetBytes(opcoes.Value.TokenAcesso));

    public bool Valido(string? recebido)
    {
        if (_esperado is null || string.IsNullOrEmpty(recebido))
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(recebido)), _esperado);
    }
}
