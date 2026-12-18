using System.Diagnostics;
using System.Globalization;
using System.Net;
using APICondominio.Tests.Comum;

namespace APICondominio.Tests.Integration;

/// <summary>
/// T076 — carga do recebimento (SC-004, Princípio VI): 100 envios de 1 MiB, 10 simultâneos, com p95 ≤ 2 s, sem erro e
/// memória do processo (que hospeda a API) ≤ 512 MB.
/// </summary>
public sealed class CargaRecebimentoTests
{
    private const int Total = 100;
    private const int Simultaneos = 10;
    private const int Tamanho = 1_048_576;

    [Fact]
    public async Task SC004_cem_envios_de_1_MiB_dez_simultaneos_com_p95_ate_2_s_sem_erro_e_memoria_ate_512_MB()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        using var cliente = api.CriarCliente();
        var dados = new string('7', Tamanho - 2) + "\r\n";

        // Aquecimento (JIT, TLS, conexões): fora da medição.
        using (var aquecimento = await api.EnviarAsync("aquecimento.txt", "x\r\n", api.Token, cliente: cliente, cancelamento: ct))
        {
            Assert.Equal(HttpStatusCode.Created, aquecimento.StatusCode);
        }

        var duracoes = new double[Total];
        var status = new HttpStatusCode[Total];
        var picoMemoria = 0L;
        using var vagas = new SemaphoreSlim(Simultaneos);
        var cronometroTotal = Stopwatch.StartNew();
        var tarefas = Enumerable.Range(0, Total).Select(async i =>
        {
            await vagas.WaitAsync(ct);
            try
            {
                var inicio = Stopwatch.GetTimestamp();
                using var resposta = await api.EnviarAsync(
                    string.Create(CultureInfo.InvariantCulture, $"carga-{i:D3}.txt"), dados, api.Token, cliente: cliente, cancelamento: ct);
                duracoes[i] = Stopwatch.GetElapsedTime(inicio).TotalMilliseconds;
                status[i] = resposta.StatusCode;
                using var processo = Process.GetCurrentProcess();
                InterlockedMax(ref picoMemoria, processo.WorkingSet64);
            }
            finally
            {
                vagas.Release();
            }
        });
        await Task.WhenAll(tarefas);
        cronometroTotal.Stop();

        Assert.All(status, s => Assert.Equal(HttpStatusCode.Created, s));
        Assert.Equal(Total + 1, api.ArquivosEntrada().Length);
        var ordenadas = duracoes.Order().ToArray();
        var p95 = ordenadas[(int)Math.Ceiling(0.95 * Total) - 1];
        TestContext.Current.SendDiagnosticMessage(
            $"Carga: {Total} envios de 1 MiB em {cronometroTotal.Elapsed.TotalSeconds:F1} s; p95 = {p95:F0} ms; pico = {picoMemoria / (1024 * 1024)} MB.");
        Assert.True(p95 <= 2000, $"p95 = {p95:F0} ms (> 2 s).");
        Assert.True(picoMemoria <= 512L * 1024 * 1024, $"Pico de memória = {picoMemoria / (1024 * 1024)} MB (> 512 MB).");
        Assert.Equal(Total + 1, api.LerAuditoria().Count(l => l.EndsWith("resultado=CRIADO", StringComparison.Ordinal)));
    }

    private static void InterlockedMax(ref long alvo, long valor)
    {
        long atual;
        while (valor > (atual = Interlocked.Read(ref alvo)) && Interlocked.CompareExchange(ref alvo, valor, atual) != atual)
        {
        }
    }
}
