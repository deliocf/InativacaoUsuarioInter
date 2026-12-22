using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace APICondominio.Tests.Comum;

/// <summary>Resposta HTTP lida pelo <see cref="ClienteLento"/>.</summary>
internal sealed record RespostaLenta(int Status, string Texto);

/// <summary>
/// Cliente que segura o servidor (T123): declara um corpo grande, envia o começo de um formulário multipart e depois um byte
/// de cada vez (ou mais nada), sem nunca terminar, enquanto espera a resposta.
/// </summary>
internal static class ClienteLento
{
    private const int TamanhoDeclarado = 100_000;

    /// <summary>
    /// Envia e devolve a resposta que chegar com o corpo ainda incompleto. <paramref name="gotejar"/> falso = o envio para
    /// depois do começo. A espera é limitada por <paramref name="limite"/>.
    /// </summary>
    public static async Task<RespostaLenta> EnviarAsync(
        Uri baseHttps, string caminho, TimeSpan limite, bool gotejar = true, string? cookie = null, CancellationToken cancelamento = default)
    {
        ArgumentNullException.ThrowIfNull(baseHttps);
        using var prazo = CancellationTokenSource.CreateLinkedTokenSource(cancelamento);
        prazo.CancelAfter(limite);
        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(baseHttps.Host, baseHttps.Port, prazo.Token);
        await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, prazo.Token);

        var inicio = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"POST {caminho} HTTP/1.1\r\nHost: {baseHttps.Authority}\r\n")
            .Append("Content-Type: multipart/form-data; boundary=limite\r\n")
            .Append(CultureInfo.InvariantCulture, $"Content-Length: {TamanhoDeclarado}\r\n");
        if (cookie is { Length: > 0 })
        {
            inicio.Append(CultureInfo.InvariantCulture, $"Cookie: {cookie}\r\n");
        }

        inicio.Append("\r\n--limite\r\nContent-Disposition: form-data; name=\"Dados\"\r\n\r\n");
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(inicio.ToString()), prazo.Token);
        await ssl.FlushAsync(prazo.Token);

        var leitura = LerRespostaAsync(ssl, prazo.Token);
        while (gotejar && !leitura.IsCompleted)
        {
            try
            {
                await ssl.WriteAsync("1"u8.ToArray(), prazo.Token);
            }
            catch (IOException)
            {
                break;
            }

            await Task.WhenAny(leitura, Task.Delay(50, prazo.Token));
        }

        return await leitura;
    }

    /// <summary>Lê os cabeçalhos e o começo do corpo da resposta, que basta para as asserções.</summary>
    private static async Task<RespostaLenta> LerRespostaAsync(SslStream ssl, CancellationToken cancelamento)
    {
        var recebido = new MemoryStream();
        var bloco = new byte[4096];
        while (true)
        {
            var lidos = await ssl.ReadAsync(bloco, cancelamento);
            recebido.Write(bloco, 0, lidos);
            var texto = Encoding.UTF8.GetString(recebido.ToArray());
            var fim = texto.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            var completo = fim >= 0
                && (texto.Contains("Content-Length: 0\r\n", StringComparison.OrdinalIgnoreCase)
                    || texto.EndsWith("\r\n0\r\n\r\n", StringComparison.Ordinal));
            if (completo || (lidos == 0 && fim >= 0))
            {
                return new RespostaLenta(int.Parse(texto.AsSpan(9, 3), CultureInfo.InvariantCulture), texto);
            }

            if (lidos == 0)
            {
                throw new IOException("Conexão encerrada pelo servidor sem resposta.");
            }
        }
    }
}
