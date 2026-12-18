using System.Text.RegularExpressions;
using APICondominio.Tests.Comum;

namespace APICondominio.Tests.Contract;

/// <summary>Expressão do layout contratual de <c>log_recebimento.log</c> (contracts/auditoria-recebimento.md).</summary>
internal static partial class ContratoAuditoria
{
    [GeneratedRegex(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}[+-]\d{2}:\d{2} \| (integracao|upload) \| (origem=[^|\s]+|usuario=[^|]+) \| arquivo=[^|\r\n]{1,200} \| sha256=([0-9a-f]{64}|-) \| resultado=(CRIADO|IDENTICO|CONFLITO|INVALIDO|NAO_AUTORIZADO|BLOQUEADO|GRANDE_DEMAIS|FALHA|INDISPONIVEL)$",
        RegexOptions.CultureInvariant)]
    public static partial Regex Linha { get; }
}

/// <summary>
/// T009 — contrato da auditoria contra a API real: layout de cada linha, sem BOM, terminada em CRLF, somente acréscimo
/// e sem token nem conteúdo.
/// </summary>
public sealed class AuditoriaContratoTests
{
    [Fact]
    public async Task Cada_tentativa_gera_uma_linha_no_layout_do_contrato_sem_token_nem_conteudo()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        const string conteudo = "12345678901;1;Conteudo Sigiloso";

        (await api.EnviarAsync("movimento_001.txt", conteudo, api.Token, cancelamento: ct)).Dispose();
        (await api.EnviarAsync("movimento_001.txt", conteudo, api.Token, cancelamento: ct)).Dispose();
        (await api.EnviarAsync("movimento_001.txt", "outro", api.Token, cancelamento: ct)).Dispose();
        (await api.EnviarAsync("a.exe", conteudo, api.Token, cancelamento: ct)).Dispose();
        (await api.EnviarAsync("b.txt", conteudo, "token-errado-SEGREDO", cancelamento: ct)).Dispose();

        var bytes = await File.ReadAllBytesAsync(api.CaminhoAuditoria, ct);
        var texto = System.Text.Encoding.UTF8.GetString(bytes);
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.EndsWith("\r\n", texto, StringComparison.Ordinal);
        var linhas = api.LerAuditoria();
        Assert.Equal(5, linhas.Length);
        Assert.All(linhas, l => Assert.Matches(ContratoAuditoria.Linha, l));
        Assert.EndsWith("resultado=CRIADO", linhas[0], StringComparison.Ordinal);
        Assert.EndsWith("resultado=IDENTICO", linhas[1], StringComparison.Ordinal);
        Assert.EndsWith("resultado=CONFLITO", linhas[2], StringComparison.Ordinal);
        Assert.EndsWith("resultado=INVALIDO", linhas[3], StringComparison.Ordinal);
        Assert.EndsWith("resultado=NAO_AUTORIZADO", linhas[4], StringComparison.Ordinal);
        Assert.Contains("origem=127.0.0.1", linhas[0], StringComparison.Ordinal);
        Assert.DoesNotContain(api.Token, texto, StringComparison.Ordinal);
        Assert.DoesNotContain("SEGREDO", texto, StringComparison.Ordinal);
        Assert.DoesNotContain("Conteudo Sigiloso", texto, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Auditoria_nunca_eh_truncada_entre_reinicios()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var api = await FabricaApi.IniciarAsync(cancelamento: ct);
        (await api.EnviarAsync("a.txt", "1", api.Token, cancelamento: ct)).Dispose();

        await api.PararAsync();
        await api.IniciarAsync(ct);
        (await api.EnviarAsync("b.txt", "2", api.Token, cancelamento: ct)).Dispose();

        Assert.Equal(2, api.LerAuditoria().Length);
    }
}
