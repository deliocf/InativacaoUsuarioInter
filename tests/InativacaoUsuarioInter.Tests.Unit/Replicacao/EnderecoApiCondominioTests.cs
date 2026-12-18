using InativacaoUsuarioInter.Service.Replicacao;

namespace InativacaoUsuarioInter.Tests.Unit.Replicacao;

/// <summary>T036 — tabela "Endereço" de specs/003-api-condominio/contracts/entrega-inter.md.</summary>
public sealed class EnderecoApiCondominioTests
{
    [Theory]
    [InlineData("https://api.condominio.com.br", "https://api.condominio.com.br/api/arquivos", "https://api.condominio.com.br/saude")]
    [InlineData("https://api.condominio.com.br/", "https://api.condominio.com.br/api/arquivos", "https://api.condominio.com.br/saude")]
    [InlineData("https://host/APICondominio/", "https://host/APICondominio/api/arquivos", "https://host/APICondominio/saude")]
    [InlineData("https://host/APICondominio", "https://host/APICondominio/api/arquivos", "https://host/APICondominio/saude")]
    [InlineData("https://host/api/arquivos", "https://host/api/arquivos", "https://host/saude")]
    [InlineData("https://host/API/Arquivos/", "https://host/api/arquivos", "https://host/saude")]
    [InlineData("https://host:8443/x/api/arquivos", "https://host:8443/x/api/arquivos", "https://host:8443/x/saude")]
    public void Deriva_envio_e_sonda(string baseUrl, string envio, string saude)
    {
        Assert.True(EnderecoApiCondominio.TentarCriar(baseUrl, permitirHttpLocal: false, out var endereco, out var erro), erro);

        Assert.Equal(envio, endereco!.Envio.ToString(), ignoreCase: true);
        Assert.Equal(saude, endereco.Saude.ToString(), ignoreCase: true);
    }

    [Theory]
    [InlineData("http://localhost:5000", true, true)]
    [InlineData("http://127.0.0.1:5000", true, true)]
    [InlineData("http://localhost:5000", false, false)]
    [InlineData("http://api.condominio.com.br", true, false)]
    [InlineData("https://api.condominio.com.br", false, true)]
    public void Http_so_para_localhost_em_Development_e_Testing(string baseUrl, bool permitirHttpLocal, bool aceito) =>
        Assert.Equal(aceito, EnderecoApiCondominio.TentarCriar(baseUrl, permitirHttpLocal, out _, out _));

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    [InlineData("Production", false)]
    [InlineData("Staging", false)]
    [InlineData(null, false)]
    public void Ambientes_que_permitem_http_local(string? ambiente, bool permite) =>
        Assert.Equal(permite, EnderecoApiCondominio.PermiteHttpLocal(ambiente));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("api.condominio.com.br")]
    [InlineData("https://usuario:senha@host")]
    [InlineData("https://host/?x=1")]
    [InlineData("https://host/#frag")]
    public void Valores_invalidos_sao_recusados_sem_ecoar_o_valor(string? baseUrl)
    {
        Assert.False(EnderecoApiCondominio.TentarCriar(baseUrl, permitirHttpLocal: true, out var endereco, out var erro));

        Assert.Null(endereco);
        Assert.StartsWith("APICondominio:BaseUrl", erro, StringComparison.Ordinal);
        Assert.DoesNotContain("senha", erro, StringComparison.Ordinal);
    }
}
