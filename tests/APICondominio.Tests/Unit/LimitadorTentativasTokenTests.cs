using APICondominio.Configuracao;
using APICondominio.Recebimento;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace APICondominio.Tests.Unit;

/// <summary>T026 — limite de tentativas por origem com relógio simulado (FR-002a, research R-08).</summary>
public sealed class LimitadorTentativasTokenTests
{
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public void T089_RegistrarFalha_informa_so_o_inicio_do_bloqueio()
    {
        var limitador = Criar();

        var resultados = Enumerable.Range(0, 6).Select(_ => limitador.RegistrarFalha("203.0.113.10")).ToArray();

        Assert.Equal([false, false, false, false, true, false], resultados);
    }

    [Fact]
    public async Task T119_tentativas_simultaneas_nunca_passam_do_limite_de_validacoes()
    {
        var limitador = Criar();
        var validacoes = 0;

        var resultados = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(() => limitador.Tentar(
            "203.0.113.10",
            () =>
            {
                Interlocked.Increment(ref validacoes);
                return false;
            },
            out var _))));

        Assert.Equal(5, validacoes);
        Assert.Equal(4, resultados.Count(r => r == TentativaToken.Recusada));
        Assert.Single(resultados, r => r == TentativaToken.RecusadaComBloqueio);
        Assert.Equal(59, resultados.Count(r => r == TentativaToken.OrigemBloqueada));
        Assert.Equal(TentativaToken.OrigemBloqueada, limitador.Tentar("203.0.113.10", () => true, out var restante));
        Assert.Equal(TimeSpan.FromMinutes(15), restante);
        Assert.Equal(TentativaToken.Aceita, limitador.Tentar("198.51.100.7", () => true, out _));
    }

    [Fact]
    public void Cinco_falhas_em_15_min_bloqueiam_por_15_min()
    {
        var limitador = Criar();
        for (var i = 0; i < 4; i++)
        {
            limitador.RegistrarFalha("203.0.113.10");
            _relogio.Advance(TimeSpan.FromMinutes(3));
        }

        Assert.False(limitador.EstaBloqueada("203.0.113.10", out _));
        limitador.RegistrarFalha("203.0.113.10");

        Assert.True(limitador.EstaBloqueada("203.0.113.10", out var restante));
        Assert.Equal(TimeSpan.FromMinutes(15), restante);
        _relogio.Advance(TimeSpan.FromMinutes(14));
        Assert.True(limitador.EstaBloqueada("203.0.113.10", out restante));
        Assert.Equal(TimeSpan.FromMinutes(1), restante);
    }

    [Fact]
    public void Falhas_fora_da_janela_nao_somam()
    {
        var limitador = Criar();
        for (var i = 0; i < 4; i++)
        {
            limitador.RegistrarFalha("203.0.113.10");
        }

        _relogio.Advance(TimeSpan.FromMinutes(15));
        limitador.RegistrarFalha("203.0.113.10");

        Assert.False(limitador.EstaBloqueada("203.0.113.10", out _));
    }

    [Fact]
    public void Bloqueio_expira()
    {
        var limitador = Criar();
        Bloquear(limitador, "203.0.113.10");

        _relogio.Advance(TimeSpan.FromMinutes(15));

        Assert.False(limitador.EstaBloqueada("203.0.113.10", out _));
        limitador.RegistrarFalha("203.0.113.10");
        Assert.False(limitador.EstaBloqueada("203.0.113.10", out _));
    }

    [Fact]
    public void Outra_origem_nao_eh_afetada()
    {
        var limitador = Criar();
        Bloquear(limitador, "203.0.113.10");

        Assert.False(limitador.EstaBloqueada("198.51.100.7", out _));
    }

    [Fact]
    public void Teto_descarta_as_entradas_mais_antigas_sem_bloqueio_ativo()
    {
        var limitador = Criar(maximo: 100);
        Bloquear(limitador, "10.0.0.0");
        for (var i = 1; i < 100; i++)
        {
            _relogio.Advance(TimeSpan.FromMilliseconds(10));
            limitador.RegistrarFalha($"10.0.0.{i}");
        }

        Assert.Equal(100, limitador.OrigensMonitoradas);
        _relogio.Advance(TimeSpan.FromMilliseconds(10));
        limitador.RegistrarFalha("10.0.1.0");

        Assert.Equal(100, limitador.OrigensMonitoradas);
        Assert.True(limitador.Monitorada("10.0.0.0"), "a origem bloqueada nunca é descartada");
        Assert.True(limitador.EstaBloqueada("10.0.0.0", out _));
        Assert.False(limitador.Monitorada("10.0.0.1"), "a mais antiga sem bloqueio sai");
        Assert.True(limitador.Monitorada("10.0.1.0"));
    }

    [Fact]
    public void Limpeza_remove_entradas_expiradas()
    {
        var limitador = Criar();
        limitador.RegistrarFalha("203.0.113.10");
        Bloquear(limitador, "198.51.100.7");

        _relogio.Advance(TimeSpan.FromMinutes(16));
        limitador.Limpar();

        Assert.Equal(0, limitador.OrigensMonitoradas);
    }

    [Fact]
    public void Origem_hash_tem_12_hex_e_nao_contem_o_ip()
    {
        var hash = LimitadorTentativasToken.Hash("203.0.113.10");

        Assert.Matches("^[0-9a-f]{12}$", hash);
        Assert.DoesNotContain("203", hash, StringComparison.Ordinal);
    }

    private static void Bloquear(LimitadorTentativasToken limitador, string ip)
    {
        for (var i = 0; i < 5; i++)
        {
            limitador.RegistrarFalha(ip);
        }

        Assert.True(limitador.EstaBloqueada(ip, out _));
    }

    private LimitadorTentativasToken Criar(int maximo = 10_000) => new(
        Options.Create(new ProtecaoOptions { MaxOrigensMonitoradas = maximo }), _relogio, NullLogger<LimitadorTentativasToken>.Instance);
}
