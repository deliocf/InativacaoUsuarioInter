using APICondominio.Recebimento;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;

namespace APICondominio.Tests.Unit;

/// <summary>T121 — classificação das falhas de leitura do formulário, sem depender do servidor (Kestrel ou IIS).</summary>
public sealed class LimitesFormularioTests
{
    private static readonly CancellationToken Ativa = CancellationToken.None;

    [Fact]
    public void Conexao_derrubada_eh_interrupcao_mesmo_antes_de_RequestAborted()
    {
        var direta = new ConnectionResetException("The client has disconnected");
        var interna = new IOException("Falha na leitura.", direta);

        foreach (var excecao in new Exception[] { direta, interna })
        {
            Assert.True(LimitesFormulario.Interrompida(excecao, Ativa));
            Assert.False(LimitesFormulario.FalhaDeLeitura(excecao, Ativa));
            Assert.False(LimitesFormulario.ExcedeuTamanho(excecao));
        }
    }

    [Fact]
    public void Corpo_encerrado_antes_do_tamanho_declarado_ou_requisicao_abortada_eh_interrupcao()
    {
        Assert.True(LimitesFormulario.Interrompida(new BadHttpRequestException("Unexpected end of request content."), Ativa));
        Assert.True(LimitesFormulario.Interrompida(new IOException("qualquer"), new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Formulario_malformado_eh_falha_de_leitura()
    {
        // O leitor multipart usa IOException sem código do sistema para um corpo sem o delimitador final.
        var truncado = new IOException("Unexpected end of Stream, the content may have already been read by another component. ");

        Assert.True(LimitesFormulario.FalhaDeLeitura(truncado, Ativa));
        Assert.True(LimitesFormulario.FalhaDeLeitura(new InvalidDataException("Form key count limit 1024 exceeded."), Ativa));
        Assert.True(LimitesFormulario.FalhaDeLeitura(new BadHttpRequestException("Bad chunk."), Ativa));
    }

    [Fact]
    public void T123_corpo_que_esgota_o_prazo_nao_eh_formulario_invalido_nem_interrupcao()
    {
        var servidor = new BadHttpRequestException("Reading the request body timed out due to data arriving too slowly.", StatusCodes.Status408RequestTimeout);

        foreach (var excecao in new Exception[] { new PrazoLeituraException(), servidor })
        {
            Assert.True(LimitesFormulario.EsgotouPrazo(excecao));
            Assert.False(LimitesFormulario.FalhaDeLeitura(excecao, Ativa));
            Assert.False(LimitesFormulario.Interrompida(excecao, Ativa));
            Assert.False(LimitesFormulario.ExcedeuTamanho(excecao));
        }

        Assert.False(LimitesFormulario.EsgotouPrazo(new BadHttpRequestException("Bad chunk.")));
    }

    [Theory]
    [InlineData(112)] // disco cheio
    [InlineData(32)] // arquivo em uso
    public void Erro_de_disco_do_servidor_nao_eh_formulario_invalido(int codigo)
    {
        var excecao = new IOException("Erro local.", unchecked((int)0x80070000) | codigo);

        Assert.False(LimitesFormulario.FalhaDeLeitura(excecao, Ativa));
        Assert.False(LimitesFormulario.Interrompida(excecao, Ativa));
    }
}
