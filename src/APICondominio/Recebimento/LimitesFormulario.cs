using Microsoft.AspNetCore.Connections;

namespace APICondominio.Recebimento;

/// <summary>Classificação das falhas de leitura do formulário, comum à integração e ao upload (R-05, T082, T087).</summary>
internal static class LimitesFormulario
{
    /// <summary><c>COR_E_IO</c>: HResult de uma <see cref="IOException"/> criada só com mensagem.</summary>
    private const int ErroEntradaSaidaGenerico = unchecked((int)0x80131620);

    /// <summary>
    /// Só os limites de tamanho (corpo da requisição, corpo multipart e valor) significam "grande demais"; quantidade de
    /// campos, tamanho de chave, cabeçalhos multipart e linha são formulário inválido.
    /// </summary>
    public static bool ExcedeuTamanho(Exception excecao) => excecao switch
    {
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => true,
        InvalidDataException dados => dados.Message.Contains("body length limit", StringComparison.OrdinalIgnoreCase)
            || dados.Message.Contains("value length limit", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>
    /// O corpo demorou demais para chegar (T123): prazo da aplicação (<see cref="CorpoComPrazo"/>) ou 408 do servidor por
    /// taxa de envio baixa. É transitório (503 <c>SOBRECARGA</c>): o mesmo arquivo pode ser aceito num reenvio.
    /// </summary>
    public static bool EsgotouPrazo(Exception excecao) =>
        excecao is PrazoLeituraException or BadHttpRequestException { StatusCode: StatusCodes.Status408RequestTimeout };

    /// <summary>
    /// Falha de leitura do formulário que vira resposta do contrato (e não erro interno). Não entram: a tentativa
    /// interrompida pelo cliente, que segue como exceção e é auditada como <c>FALHA</c> (T111), o corpo que esgotou o prazo
    /// (<see cref="EsgotouPrazo"/>) e o erro de disco do próprio servidor, por exemplo disco cheio ao guardar o upload em
    /// arquivo temporário (T121), que não é culpa do formulário.
    /// </summary>
    public static bool FalhaDeLeitura(Exception excecao, CancellationToken abortada) =>
        !Interrompida(excecao, abortada)
        && !EsgotouPrazo(excecao)
        && excecao switch
        {
            InvalidDataException or BadHttpRequestException or EndOfStreamException => true,

            // O leitor multipart informa corpo truncado com IOException sem código do sistema operacional; um erro de disco
            // sempre traz o código (Win32 ou errno) no HResult.
            IOException io => io.HResult == ErroEntradaSaidaGenerico,
            _ => false,
        };

    /// <summary>
    /// O cliente desistiu durante a leitura: requisição abortada; conexão derrubada, que pode chegar à leitura antes de
    /// <c>RequestAborted</c> ser sinalizado (T121); ou corpo encerrado antes do <c>Content-Length</c> declarado (fechamento
    /// educado), que o Kestrel informa como "Unexpected end of request content".
    /// </summary>
    public static bool Interrompida(Exception excecao, CancellationToken abortada) =>
        abortada.IsCancellationRequested
        || excecao is ConnectionResetException or ConnectionAbortedException
        || (excecao is BadHttpRequestException && excecao.Message.Contains("Unexpected end of request content", StringComparison.OrdinalIgnoreCase))
        || (excecao.InnerException is { } interna && Interrompida(interna, abortada));
}
