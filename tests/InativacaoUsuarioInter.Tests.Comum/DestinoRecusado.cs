using System.Net;
using System.Net.Sockets;

namespace InativacaoUsuarioInter.Tests.Comum;

/// <summary>
/// Endereço local que aceita a conexão TCP e a derruba na hora (RST), para a APICondominio "fora do ar" sem esperar:
/// no Windows, conectar numa porta de loopback fechada leva ~2 s (o SYN é repetido), o que somado às retentativas
/// estoura as pausas de circuito dos testes. Um único ouvinte por processo de teste.
/// </summary>
public static class DestinoRecusado
{
    private static readonly Lazy<TcpListener> Ouvinte = new(Iniciar);

    /// <summary>Porta do ouvinte (iniciado na primeira consulta).</summary>
    public static int Porta => ((IPEndPoint)Ouvinte.Value.LocalEndpoint).Port;

    /// <summary>Endereço base HTTPS que nunca entrega (falha de conexão classificada como transitória).</summary>
    public static string BaseUrl => $"https://127.0.0.1:{Porta}";

    private static TcpListener Iniciar()
    {
        var ouvinte = new TcpListener(IPAddress.Loopback, 0);
        ouvinte.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var cliente = await ouvinte.AcceptTcpClientAsync();
                    cliente.Client.LingerState = new LingerOption(true, 0);
                }
                catch (Exception excecao) when (excecao is SocketException or ObjectDisposedException)
                {
                    // Conexão já encerrada pelo cliente; segue aceitando.
                }
            }
        });
        return ouvinte;
    }
}
