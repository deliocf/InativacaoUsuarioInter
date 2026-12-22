using APICondominio.Identidade;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace APICondominio.Tests.Unit;

/// <summary>T125 — classe da falha do seed no span <c>identidade.seed</c> (Princípio IV).</summary>
public sealed class SeedUsuarioInicialTests
{
    [Theory]
    [InlineData(5, "transitoria")] // base ocupada
    [InlineData(6, "transitoria")] // tabela bloqueada
    [InlineData(10, "transitoria")] // erro de E/S
    [InlineData(8, "definitiva")] // somente leitura
    [InlineData(11, "definitiva")] // corrompida
    [InlineData(14, "definitiva")] // não abre o arquivo
    public void Falha_do_SQLite_eh_classificada_pelo_codigo_mesmo_como_excecao_interna(int codigo, string classe)
    {
        var sqlite = new SqliteException("mensagem com C:\\caminho\\sigiloso", codigo);

        foreach (var excecao in new Exception[] { sqlite, new DbUpdateException("falha", sqlite) })
        {
            var (resultado, status) = SeedUsuarioInicial.Classificar(excecao);

            Assert.Equal(classe, resultado);
            Assert.Equal($"SQLITE_{codigo}", status);
        }
    }

    [Fact]
    public void Prazo_e_cancelamento_sao_transitorios_e_o_restante_eh_definitivo()
    {
        Assert.Equal(("transitoria", nameof(TimeoutException)), SeedUsuarioInicial.Classificar(new TimeoutException()));
        Assert.Equal(("transitoria", nameof(OperationCanceledException)), SeedUsuarioInicial.Classificar(new OperationCanceledException()));
        Assert.Equal(("definitiva", nameof(InvalidOperationException)), SeedUsuarioInicial.Classificar(new InvalidOperationException("x")));
    }
}
