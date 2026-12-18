using System.Text.Json;
using InativacaoUsuarioInter.Tests.Comum;

namespace InativacaoUsuarioInter.Tests.Integration.Saude;

/// <summary>T064 — alerta de pendência acima de 24 h (FR-042, SC-011) com relógio simulado e banco cortado.</summary>
public sealed class AlertaPendenciaTests(SqlServerFixture sql)
{
    private static JsonElement LerSaude(AmbienteTeste ambiente)
    {
        using var documento = JsonDocument.Parse(File.ReadAllText(Path.Combine(ambiente.DiretorioEstado, "saude.json")));
        return documento.RootElement.Clone();
    }

    [Fact]
    public async Task SC011_alerta_aparece_apos_24h_e_some_quando_a_pendencia_resolve()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var proxy = ProxyTcpFalhas.Iniciar(sql.Host, sql.Porta);
        await using var cenario = await Cenario.CriarAsync(
            sql, ajustarAmbiente: a => a.UsarRelogioSimulado(), conexao: b => b.StringConexaoVia(proxy.Porta), cancelamento: ct, comApi: true);
        await cenario.Banco.InserirUsuarioAsync("22222222222", 0, cancelamento: ct);
        cenario.Ambiente.Depositar("a.txt", "22222222222,1,Maria\r\n");
        var relogio = cenario.Ambiente.Relogio!;

        proxy.Cortar();
        await cenario.CicloAsync(ct);
        var saude = LerSaude(cenario.Ambiente);
        Assert.Equal("Degradado", saude.GetProperty("status").GetString());
        Assert.Equal("Indisponivel", saude.GetProperty("dependencias").GetProperty("waccess").GetProperty("status").GetString());
        Assert.Equal(0, saude.GetProperty("alertas").GetArrayLength());
        Assert.Equal(1, saude.GetProperty("backlog").GetProperty("registrosPendentes").GetInt32());

        relogio.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        await cenario.CicloAsync(ct);
        saude = LerSaude(cenario.Ambiente);
        Assert.Equal("Alerta", saude.GetProperty("status").GetString());
        var alerta = Assert.Single(saude.GetProperty("alertas").EnumerateArray());
        Assert.Equal("PENDENCIA_ACIMA_LIMITE", alerta.GetProperty("codigo").GetString());
        Assert.Equal(1, alerta.GetProperty("quantidade").GetInt32());
        Assert.Contains(cenario.Ambiente.Logs.Entradas, e => e.Mensagem.Contains("PENDENCIA_ACIMA_LIMITE", StringComparison.Ordinal));

        proxy.Restaurar();
        await Task.Delay(TimeSpan.FromSeconds(5.5), ct);
        await cenario.CicloAsync(ct);
        saude = LerSaude(cenario.Ambiente);

        Assert.Equal("Saudavel", saude.GetProperty("status").GetString());
        Assert.Equal(0, saude.GetProperty("alertas").GetArrayLength());
        Assert.Single(cenario.Ambiente.LinhasLog("Logs"));
    }

    [Fact]
    public async Task FR007a_entrega_parada_em_Output_alerta_apos_o_limite_e_some_quando_entregue()
    {
        // Feature 002 (research R-07): referência é o instante em que a entrega entrou na fila (registrada_em).
        var ct = TestContext.Current.CancellationToken;
        await using var cenario = await Cenario.CriarAsync(sql, ajustarAmbiente: a => a.UsarRelogioSimulado(), cancelamento: ct, comApi: true);
        await cenario.Banco.InserirUsuarioAsync("22222222222", 0, cancelamento: ct);
        cenario.Ambiente.Depositar("a.txt", "22222222222,1,Maria\r\n");
        var relogio = cenario.Ambiente.Relogio!;
        await cenario.ApiObrigatoria.PararAsync();

        await cenario.CicloAsync(ct);
        Assert.Equal(["a.txt"], cenario.Ambiente.Arquivos("Output"));
        Assert.DoesNotContain(
            LerSaude(cenario.Ambiente).GetProperty("alertas").EnumerateArray(),
            a => a.GetProperty("codigo").GetString() == "ENTREGA_PENDENTE_ACIMA_LIMITE");

        relogio.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        await cenario.CicloAsync(ct);
        var alerta = Assert.Single(
            LerSaude(cenario.Ambiente).GetProperty("alertas").EnumerateArray(),
            a => a.GetProperty("codigo").GetString() == "ENTREGA_PENDENTE_ACIMA_LIMITE");
        Assert.Equal(1, alerta.GetProperty("quantidade").GetInt32());

        await cenario.ApiObrigatoria.IniciarAsync(ct);
        relogio.Advance(TimeSpan.FromSeconds(6));
        await Task.Delay(TimeSpan.FromSeconds(5.5), ct);
        await cenario.CicloAsync(ct);

        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
        Assert.Contains("a.txt", cenario.ApiObrigatoria.ArquivosEntrada());
        Assert.DoesNotContain(
            LerSaude(cenario.Ambiente).GetProperty("alertas").EnumerateArray(),
            a => a.GetProperty("codigo").GetString() == "ENTREGA_PENDENTE_ACIMA_LIMITE");
    }

    [Fact]
    public async Task FR023_token_recusado_por_mais_de_24h_alerta_sem_marcar_a_API_indisponivel_e_some_apos_a_correcao()
    {
        // Feature 003 T054 (cenário 6 da US3): 401 é definitivo até a correção do token; não é indisponibilidade da
        // dependência api-condominio (chave "replicacao" do saude.json), mas a entrega parada gera o alerta.
        var ct = TestContext.Current.CancellationToken;
        const string tokenDoInter = "token-do-Inter-diferente-do-da-API-0123456789";
        await using var cenario = await Cenario.CriarAsync(
            sql,
            ajustarAmbiente: a =>
            {
                a.UsarRelogioSimulado();
                a.Configuracao["APICondominio:Token"] = tokenDoInter;
            },
            cancelamento: ct,
            comApi: true);
        await cenario.Banco.InserirUsuarioAsync("22222222222", 0, cancelamento: ct);
        cenario.Ambiente.Depositar("a.txt", "22222222222,1,Maria\r\n");
        var relogio = cenario.Ambiente.Relogio!;
        var api = cenario.ApiObrigatoria;

        await cenario.CicloAsync(ct);
        Assert.Equal(["a.txt"], cenario.Ambiente.Arquivos("Output"));

        relogio.Advance(TimeSpan.FromHours(24) + TimeSpan.FromMinutes(1));
        await cenario.CicloAsync(ct);
        var saude = LerSaude(cenario.Ambiente);
        var alerta = Assert.Single(
            saude.GetProperty("alertas").EnumerateArray(),
            a => a.GetProperty("codigo").GetString() == "ENTREGA_PENDENTE_ACIMA_LIMITE");
        Assert.Equal(1, alerta.GetProperty("quantidade").GetInt32());
        Assert.Equal("Disponivel", saude.GetProperty("dependencias").GetProperty("replicacao").GetProperty("status").GetString());
        Assert.Equal(2, api.Injetor.Requisicoes);
        Assert.All(api.LerAuditoria(), l => Assert.EndsWith("resultado=NAO_AUTORIZADO", l, StringComparison.Ordinal));

        await api.PararAsync();
        api.Reconfigurar("Autenticacao:TokenAcesso", tokenDoInter);
        await api.IniciarAsync(ct);
        relogio.Advance(TimeSpan.FromHours(1));
        await cenario.CicloAsync(ct);

        Assert.Empty(cenario.Ambiente.Arquivos("Output"));
        Assert.Equal(["a.txt"], api.ArquivosEntrada());
        Assert.DoesNotContain(
            LerSaude(cenario.Ambiente).GetProperty("alertas").EnumerateArray(),
            a => a.GetProperty("codigo").GetString() == "ENTREGA_PENDENTE_ACIMA_LIMITE");
    }
}
