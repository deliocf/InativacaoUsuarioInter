using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace APICondominio.Tests.Comum;

/// <summary>
/// Formulário multipart enviado em duas partes: <c>NomeArquivo</c> e <c>Dados</c> saem na hora; <c>TokenAcesso</c> só depois
/// de <see cref="Liberar"/>. Mantém a requisição em andamento no servidor (T119).
/// </summary>
internal sealed class CorpoSegurado : HttpContent
{
    private readonly TaskCompletionSource _liberado = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly byte[] _inicio;
    private readonly byte[] _fim;

    public CorpoSegurado(string nome, string dados, string token)
    {
        _inicio = Encoding.UTF8.GetBytes(Campo("NomeArquivo", nome) + Campo("Dados", dados));
        _fim = Encoding.UTF8.GetBytes(Campo("TokenAcesso", token) + "--limite--\r\n");
        Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=limite");
    }

    public void Liberar() => _liberado.TrySetResult();

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        await stream.WriteAsync(_inicio);
        await stream.FlushAsync();
        await _liberado.Task;
        await stream.WriteAsync(_fim);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _inicio.Length + _fim.Length;
        return true;
    }

    private static string Campo(string nome, string valor) =>
        $"--limite\r\nContent-Disposition: form-data; name=\"{nome}\"\r\n\r\n{valor}\r\n";
}
