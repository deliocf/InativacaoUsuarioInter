using InativacaoUsuarioInter.Service.Configuracao;
using InativacaoUsuarioInter.Service.Replicacao;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace InativacaoUsuarioInter.Tests.Unit.Replicacao;

/// <summary>T051 — agenda de reenvio em memória com relógio simulado (research R-10).</summary>
public sealed class AgendaReenvioTests
{
    private readonly FakeTimeProvider _relogio = new(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));

    private AgendaReenvio Criar() => new(Options.Create(new APICondominioOptions()), _relogio);

    [Fact]
    public void Recusa_definitiva_so_volta_depois_de_60_min_e_nao_afeta_os_outros()
    {
        var agenda = Criar();

        agenda.RegistrarRecusa("h1", "a.txt");

        Assert.False(agenda.Elegivel("h1", "a.txt"));
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(59));
        Assert.False(agenda.Elegivel("h1", "a.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(1));
        Assert.True(agenda.Elegivel("h1", "a.txt"));
    }

    [Fact]
    public void Mesmo_hash_com_outro_nome_eh_outra_entrega()
    {
        var agenda = Criar();

        agenda.RegistrarRecusa("h1", "a.txt");

        Assert.True(agenda.Elegivel("h1", "b.txt"));
    }

    [Fact]
    public void Erro_401_suspende_a_fila_por_60_min_e_depois_libera_uma_unica_sonda()
    {
        var agenda = Criar();

        agenda.SuspenderDependencia();

        Assert.False(agenda.Elegivel("h1", "a.txt"));
        Assert.False(agenda.Elegivel("h2", "b.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(60));
        Assert.True(agenda.Elegivel("h1", "a.txt"));
        Assert.True(agenda.EhSonda("h1", "a.txt"));
        Assert.False(agenda.Elegivel("h2", "b.txt"));
        Assert.False(agenda.Elegivel("h3", "c.txt"));

        // A sonda continua sendo a mesma até ter resposta.
        Assert.True(agenda.Elegivel("h1", "a.txt"));
    }

    [Fact]
    public void Sucesso_da_sonda_libera_todas_no_mesmo_ciclo()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));
        Assert.True(agenda.Elegivel("h1", "a.txt"));

        agenda.LiberarDependencia();

        Assert.True(agenda.Elegivel("h2", "b.txt"));
        Assert.True(agenda.Elegivel("h3", "c.txt"));
        Assert.False(agenda.DependenciaSuspensa);
    }

    [Fact]
    public void Novo_401_na_sonda_suspende_outra_hora()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));
        Assert.True(agenda.Elegivel("h1", "a.txt"));

        agenda.SuspenderDependencia();

        Assert.False(agenda.Elegivel("h1", "a.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(60));
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        Assert.True(agenda.EhSonda("h2", "b.txt"));
    }

    [Fact]
    public void Arquivo_em_espera_propria_nao_vira_sonda()
    {
        var agenda = Criar();
        agenda.RegistrarRecusa("h1", "a.txt");
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));

        agenda.RegistrarRecusa("h1", "a.txt");

        Assert.False(agenda.Elegivel("h1", "a.txt"));
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        Assert.True(agenda.EhSonda("h2", "b.txt"));
    }

    [Theory]
    [InlineData(30, 30)]
    [InlineData(null, 15)]
    public void Erro_429_respeita_o_Retry_After_ou_a_espera_padrao(int? segundosOuNulo, int minutosOuSegundos)
    {
        var agenda = Criar();
        var espera = segundosOuNulo is { } s ? TimeSpan.FromSeconds(s) : TimeSpan.FromMinutes(minutosOuSegundos);

        agenda.RegistrarAdiamento("h1", "a.txt", segundosOuNulo is { } valor ? TimeSpan.FromSeconds(valor) : null);

        Assert.False(agenda.Elegivel("h1", "a.txt"));
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        _relogio.Advance(espera - TimeSpan.FromSeconds(1));
        Assert.False(agenda.Elegivel("h1", "a.txt"));
        _relogio.Advance(TimeSpan.FromSeconds(1));
        Assert.True(agenda.Elegivel("h1", "a.txt"));
    }

    [Fact]
    public void Intervalos_vem_da_configuracao()
    {
        var agenda = new AgendaReenvio(
            Options.Create(new APICondominioOptions { IntervaloReenvioDefinitivoMinutos = 5, EsperaPadrao429Minutos = 2 }), _relogio);

        agenda.RegistrarRecusa("h1", "a.txt");
        agenda.RegistrarAdiamento("h2", "b.txt", null);
        _relogio.Advance(TimeSpan.FromMinutes(2));

        Assert.False(agenda.Elegivel("h1", "a.txt"));
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(3));
        Assert.True(agenda.Elegivel("h1", "a.txt"));
    }

    [Fact]
    public void Nova_instancia_reinicio_torna_tudo_elegivel()
    {
        var agenda = Criar();
        agenda.RegistrarRecusa("h1", "a.txt");
        agenda.RegistrarAdiamento("h2", "b.txt", TimeSpan.FromHours(1));
        agenda.SuspenderDependencia();

        var reiniciada = Criar();

        Assert.True(reiniciada.Elegivel("h1", "a.txt"));
        Assert.True(reiniciada.Elegivel("h2", "b.txt"));
        Assert.True(reiniciada.Elegivel("h3", "c.txt"));
    }

    [Fact]
    public void Sucesso_remove_o_arquivo_da_agenda()
    {
        var agenda = Criar();
        agenda.RegistrarRecusa("h1", "a.txt");

        agenda.RegistrarSucesso("h1", "a.txt");

        Assert.True(agenda.Elegivel("h1", "a.txt"));
    }

    [Fact]
    public void T080_sonda_descartada_por_nao_poder_ser_enviada_libera_a_proxima_no_mesmo_ciclo()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));

        Assert.True(agenda.Elegivel("h1", "a.txt"));
        agenda.DescartarSonda("h1", "a.txt");

        Assert.True(agenda.Elegivel("h2", "b.txt"));
        Assert.True(agenda.EhSonda("h2", "b.txt"));
        Assert.False(agenda.Elegivel("h3", "c.txt"));
    }

    [Fact]
    public void T080_sonda_com_conteudo_invalido_nao_trava_a_fila()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));

        Assert.True(agenda.Elegivel("h1", "a.txt"));
        agenda.RegistrarRecusa("h1", "a.txt");

        // Mesmo ciclo: a sonda em espera própria deixa de bloquear; a próxima entrega vira sonda.
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        Assert.True(agenda.EhSonda("h2", "b.txt"));
    }

    [Fact]
    public void T080_sonda_que_saiu_da_fila_nao_bloqueia_o_ciclo_seguinte()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h1", "a.txt"));

        // Ciclo seguinte: h1 não está mais entre as pendentes (sem resposta registrada); outra entrega vira a sonda.
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        Assert.True(agenda.EhSonda("h2", "b.txt"));
        Assert.False(agenda.Elegivel("h3", "c.txt"));
    }

    [Fact]
    public void T097_429_na_sonda_mantem_a_fila_suspensa_ate_o_Retry_After_sem_nova_sonda_no_ciclo()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h1", "a.txt"));

        agenda.RegistrarAdiamento("h1", "a.txt", TimeSpan.FromMinutes(2));
        agenda.ManterSuspensao(TimeSpan.FromMinutes(2));

        // Mesmo ciclo: ninguém mais é tentado (o token não foi avaliado; nada prova que foi aceito).
        Assert.True(agenda.DependenciaSuspensa);
        Assert.False(agenda.Elegivel("h2", "b.txt"));
        Assert.False(agenda.Elegivel("h3", "c.txt"));
        _relogio.Advance(TimeSpan.FromSeconds(119));
        agenda.IniciarCiclo();
        Assert.False(agenda.Elegivel("h2", "b.txt"));

        // Vencido o Retry-After, de novo uma única sonda.
        _relogio.Advance(TimeSpan.FromSeconds(1));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h1", "a.txt"));
        Assert.False(agenda.Elegivel("h2", "b.txt"));
    }

    [Fact]
    public void T103_sonda_sem_prova_do_token_mantem_a_suspensao_pelo_intervalo()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));
        Assert.True(agenda.Elegivel("h1", "a.txt"));

        agenda.RegistrarRecusa("h1", "a.txt");
        agenda.ManterSuspensao(espera: null);

        Assert.False(agenda.Elegivel("h2", "b.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(59));
        agenda.IniciarCiclo();
        Assert.False(agenda.Elegivel("h2", "b.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(1));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h2", "b.txt"));
        Assert.True(agenda.EhSonda("h2", "b.txt"));
    }

    [Fact]
    public void T112_sonda_com_falha_transitoria_nao_eh_repetida_antes_do_intervalo()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h1", "a.txt"));

        // Falha transitória (sem agenda própria do arquivo): a suspensão é renovada pelo intervalo.
        agenda.ManterSuspensao(espera: null);

        _relogio.Advance(TimeSpan.FromMinutes(10));
        agenda.IniciarCiclo();
        Assert.False(agenda.Elegivel("h1", "a.txt"));
        Assert.False(agenda.Elegivel("h2", "b.txt"));
        _relogio.Advance(TimeSpan.FromMinutes(50));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h1", "a.txt"));
        Assert.False(agenda.Elegivel("h2", "b.txt"));
    }

    [Fact]
    public void T114_apos_resposta_sem_prova_do_token_a_mesma_entrega_volta_a_ser_a_sonda()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(60));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h1", "a.txt"));

        agenda.RegistrarRecusa("h1", "a.txt");
        agenda.ManterSuspensao(espera: null);

        // No intervalo seguinte, a primeira pendente (a mesma) é consultada primeiro e volta a ser a sonda.
        _relogio.Advance(TimeSpan.FromMinutes(60));
        agenda.IniciarCiclo();
        Assert.True(agenda.Elegivel("h1", "a.txt"));
        Assert.True(agenda.EhSonda("h1", "a.txt"));
        Assert.False(agenda.Elegivel("h2", "b.txt"));
    }

    [Fact]
    public void T103_manter_suspensao_sem_fila_suspensa_nao_suspende()
    {
        var agenda = Criar();

        agenda.ManterSuspensao(TimeSpan.FromMinutes(2));

        Assert.False(agenda.DependenciaSuspensa);
        Assert.True(agenda.Elegivel("h1", "a.txt"));
    }

    [Fact]
    public void T080_novo_ciclo_nao_libera_a_fila_antes_do_intervalo()
    {
        var agenda = Criar();
        agenda.SuspenderDependencia();
        _relogio.Advance(TimeSpan.FromMinutes(30));

        agenda.IniciarCiclo();

        Assert.False(agenda.Elegivel("h1", "a.txt"));
        Assert.False(agenda.Elegivel("h2", "b.txt"));
    }
}
