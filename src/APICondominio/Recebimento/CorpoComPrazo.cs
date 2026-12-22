using APICondominio.Configuracao;
using Microsoft.Extensions.Options;

namespace APICondominio.Recebimento;

/// <summary>O corpo da requisição não terminou de chegar dentro de <c>Recebimento:TimeoutRecepcaoSegundos</c> (T123).</summary>
internal sealed class PrazoLeituraException : IOException
{
    public PrazoLeituraException()
        : this(null)
    {
    }

    public PrazoLeituraException(Exception? interna)
        : base("O corpo da requisição não chegou dentro do prazo.", interna)
    {
    }
}

/// <summary>
/// Corpo da requisição com prazo total de leitura (T123, Princípios II e VI): a taxa mínima do servidor deixa um cliente
/// lento enviar por mais de uma hora. O prazo fica no corpo, e não no <c>CancellationToken</c> de <c>ReadFormAsync</c>,
/// porque cancelar aquele token derruba a conexão e o cliente nunca receberia a resposta.
/// </summary>
internal sealed class CorpoComPrazo(Stream corpo, CancellationToken prazo) : Stream
{
    public override bool CanRead => corpo.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <summary>Começa a contar agora o prazo de leitura do corpo desta requisição.</summary>
    public static void Aplicar(HttpContext contexto)
    {
        var opcoes = contexto.RequestServices.GetRequiredService<IOptions<RecebimentoOptions>>().Value;
        var prazo = new CancellationTokenSource(TimeSpan.FromSeconds(opcoes.TimeoutRecepcaoSegundos));
        contexto.Response.RegisterForDispose(prazo);
        contexto.Request.Body = new CorpoComPrazo(contexto.Request.Body, prazo.Token);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (prazo.IsCancellationRequested)
        {
            throw new PrazoLeituraException();
        }

        using var ligado = CancellationTokenSource.CreateLinkedTokenSource(prazo, cancellationToken);
        try
        {
            return await corpo.ReadAsync(buffer, ligado.Token);
        }
        catch (OperationCanceledException excecao) when (prazo.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new PrazoLeituraException(excecao);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <summary>Leitura síncrona não aceita prazo; o servidor também não a permite.</summary>
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
