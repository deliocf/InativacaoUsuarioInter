using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace APICondominio.Tests.Comum;

/// <summary>
/// Cliente que desiste no meio do envio (T111): abre HTTPS (HTTP/1.1), declara um <c>Content-Length</c> maior que o
/// corpo, envia parte de um formulário multipart e derruba a conexão.
/// </summary>
internal static class ClienteAbortado
{
    public static async Task EnviarEAbortarAsync(Uri baseHttps, string caminho, string? cookie, bool abrupto, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(baseHttps);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(baseHttps.Host, baseHttps.Port, cancelamento);
        await using var ssl = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, cancelamento);

        const string parcial =
            "--limite\r\nContent-Disposition: form-data; name=\"NomeArquivo\"\r\n\r\nabortado.txt\r\n"
            + "--limite\r\nContent-Disposition: form-data; name=\"Dados\"\r\n\r\n12345678901;1;Mar";
        var cabecalho = new StringBuilder()
            .Append(System.Globalization.CultureInfo.InvariantCulture, $"POST {caminho} HTTP/1.1\r\n")
            .Append(System.Globalization.CultureInfo.InvariantCulture, $"Host: {baseHttps.Authority}\r\n")
            .Append("Content-Type: multipart/form-data; boundary=limite\r\n")
            .Append("Content-Length: 100000\r\n");
        if (cookie is { Length: > 0 })
        {
            cabecalho.Append(System.Globalization.CultureInfo.InvariantCulture, $"Cookie: {cookie}\r\n");
        }

        cabecalho.Append("\r\n").Append(parcial);
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(cabecalho.ToString()), cancelamento);
        await ssl.FlushAsync(cancelamento);
        await Task.Delay(300, cancelamento);

        if (abrupto)
        {
            // Desistência abrupta (RST), como um cliente que caiu.
            tcp.Client.LingerState = new LingerOption(true, 0);
            tcp.Client.Close();
            return;
        }

        // Desistência educada: fecha o TLS e o envio (FIN) antes de completar o corpo declarado.
        await ssl.ShutdownAsync();
        tcp.Client.Shutdown(SocketShutdown.Send);
        await Task.Delay(500, cancelamento);
    }

    /// <summary>Espera a auditoria ter ao menos uma linha (a tentativa interrompida é registrada em melhor esforço).</summary>
    public static async Task<string[]> EsperarAuditoriaAsync(FabricaApi api, CancellationToken cancelamento)
    {
        ArgumentNullException.ThrowIfNull(api);
        var limite = DateTime.UtcNow.AddSeconds(10);
        string[] linhas = [];
        while (DateTime.UtcNow < limite)
        {
            linhas = [.. api.LerAuditoria()];
            if (linhas.Length > 0)
            {
                return linhas;
            }

            await Task.Delay(50, cancelamento);
        }

        return linhas;
    }
}
