using System.Diagnostics;
using System.Globalization;
using APICondominio.Auditoria;
using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Telemetria;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace APICondominio.Pages;

/// <summary>
/// <c>/</c> — upload manual (US5, contracts/interface-web.md "Resultado do upload"): um <c>.txt</c> ou <c>.json</c> gravado
/// com o nome e os bytes originais pelo mesmo <see cref="IGravadorDestino"/> da integração, com auditoria no canal
/// <c>upload</c>. Só autenticado e sem troca pendente (filtro global); a extensão é conferida no servidor.
/// </summary>
internal sealed partial class IndexModel(
    IGravadorDestino gravador,
    IEscritorAuditoria auditoria,
    IOptions<RecebimentoOptions> recebimento,
    LimitadorConcorrencia limitador,
    ILogger<IndexModel> logger) : PageModel
{
    public string? Aviso { get; private set; }

    public string? Mensagem { get; private set; }

    public bool Sucesso { get; private set; }

    public string? NomeSelecionado { get; private set; }

    public void OnGet() => Aviso = TempData["Aviso"] as string;

    public async Task<IActionResult> OnPostAsync(IFormFile? arquivo)
    {
        var inicio = Stopwatch.GetTimestamp();
        using var atividade = Instrumentacao.IniciarRaiz("recebimento.upload", ActivityKind.Server);
        atividade?.SetTag(Instrumentacao.Atributos.Canal, "upload");
        var correlacao = atividade?.TraceId.ToHexString() ?? HttpContext.TraceIdentifier;
        var usuario = User.Identity?.Name;
        var nome = arquivo is null ? null : Path.GetFileName(arquivo.FileName);
        NomeSelecionado = nome;

        var (resultado, codigo, sha256, motivo) = await ProcessarAsync(arquivo, nome);
        var nomeAuditoria = EscritorAuditoria.Sanitizar(nome);
        try
        {
            await auditoria.RegistrarAsync(LinhaAuditoria.Upload(usuario, nome, sha256, resultado), CancellationToken.None);
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            LogAuditoria(logger, excecao.GetType().Name);
            if (resultado.Aceito())
            {
                // FR-032: sem auditoria o aceite não é confirmado; um novo envio dá "já havia sido recebido" e gera a linha.
                (resultado, codigo) = (ResultadoRecebimento.Falha, CodigosRecebimento.AuditoriaIndisponivel);
            }
        }

        Sucesso = resultado.Aceito();
        Mensagem = Texto(resultado, motivo, nome, correlacao, recebimento.Value.TamanhoMaximoBytes);
        atividade?.SetTag(Instrumentacao.Atributos.Arquivo, nomeAuditoria);
        atividade?.SetTag(Instrumentacao.Atributos.Resultado, Instrumentacao.Classe(resultado.StatusHttp()));
        atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, codigo ?? resultado.Texto());
        if (sha256 is not null)
        {
            atividade?.SetTag(Instrumentacao.Atributos.ChaveIdempotencia, sha256);
        }

        var tags = new TagList { { Instrumentacao.Atributos.Canal, "upload" }, { Instrumentacao.Atributos.Resultado, resultado.Texto() } };
        Instrumentacao.Recebimentos.Add(1, tags);
        Instrumentacao.DuracaoRecebimento.Record(Stopwatch.GetElapsedTime(inicio).TotalMilliseconds, tags);
        LogUpload(logger, nomeAuditoria, resultado.Texto(), codigo);
        return Page();
    }

    private async Task<(ResultadoRecebimento Resultado, string? Codigo, string? Sha256, string? Motivo)> ProcessarAsync(
        IFormFile? arquivo, string? nome)
    {
        if (arquivo is null)
        {
            return (ResultadoRecebimento.Invalido, CodigosRecebimento.CampoAusente, null, "nenhum arquivo selecionado");
        }

        var (valido, nomeFinal, codigoNome) = ValidadorNomeArquivo.Validar(nome, CanalRecebimento.Upload);
        if (!valido)
        {
            return codigoNome == CodigosRecebimento.ExtensaoNaoAceita
                ? (ResultadoRecebimento.Invalido, codigoNome, null, "extensão não permitida (somente .txt e .json)")
                : (ResultadoRecebimento.Invalido, codigoNome, null, "nome inválido");
        }

        if (arquivo.Length == 0)
        {
            return (ResultadoRecebimento.Invalido, CodigosRecebimento.DadosVazios, null, "arquivo vazio");
        }

        if (arquivo.Length > recebimento.Value.TamanhoMaximoBytes)
        {
            return (ResultadoRecebimento.GrandeDemais, CodigosRecebimento.LimiteExcedido, null, null);
        }

        using var vaga = await limitador.AdquirirAsync(HttpContext.RequestAborted);
        if (!vaga.IsAcquired)
        {
            return (ResultadoRecebimento.Indisponivel, CodigosRecebimento.Sobrecarga, null, null);
        }

        await using var conteudo = arquivo.OpenReadStream();

        // Uma vez iniciada, a gravação termina mesmo se o navegador desistir (a auditoria precisa refletir o destino).
        var gravacao = await gravador.GravarBytesAsync(nomeFinal!, conteudo, arquivo.Length, CancellationToken.None);
        return (gravacao.Resultado, gravacao.Codigo, gravacao.Sha256, null);
    }

    internal static string Texto(ResultadoRecebimento resultado, string? motivo, string? nome, string correlacao, long limiteBytes) =>
        resultado switch
        {
            ResultadoRecebimento.Criado => $"Arquivo {nome} recebido com sucesso.",
            ResultadoRecebimento.Identico => $"O arquivo {nome} já havia sido recebido com o mesmo conteúdo.",
            ResultadoRecebimento.Conflito =>
                $"Já existe um arquivo {nome} com conteúdo diferente aguardando processamento. Renomeie o arquivo ou aguarde.",
            ResultadoRecebimento.Invalido => $"Arquivo inválido: {motivo ?? "nome inválido"}",
            ResultadoRecebimento.GrandeDemais => string.Create(
                CultureInfo.InvariantCulture, $"Arquivo maior que o limite de {limiteBytes / 1024} KB."),
            _ => $"Não foi possível gravar o arquivo agora. Tente novamente; se persistir, contate o suporte (código {correlacao}).",
        };

    [LoggerMessage(Level = LogLevel.Information, Message = "Upload de {Arquivo}: {Resultado} ({Codigo}).")]
    private static partial void LogUpload(ILogger logger, string arquivo, string resultado, string? codigo);

    [LoggerMessage(Level = LogLevel.Error, Message = "Auditoria do upload indisponível ({TipoExcecao}).")]
    private static partial void LogAuditoria(ILogger logger, string tipoExcecao);
}
