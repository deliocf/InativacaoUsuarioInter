using System.Diagnostics;
using System.Globalization;
using APICondominio.Auditoria;
using APICondominio.Configuracao;
using APICondominio.Recebimento;
using APICondominio.Telemetria;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace APICondominio.Pages;

/// <summary>
/// <c>/</c> — upload manual (US5, contracts/interface-web.md "Resultado do upload"): um <c>.txt</c> ou <c>.json</c> gravado
/// com o nome e os bytes originais pelo mesmo <see cref="IGravadorDestino"/> da integração, com auditoria no canal
/// <c>upload</c>. Só autenticado e sem troca pendente (filtro global); a extensão é conferida no servidor.
/// O formulário é lido no handler, e não pela validação automática de antiforgery, para que um arquivo acima do limite da
/// requisição também receba a mensagem <c>GRANDE_DEMAIS</c> e a linha de auditoria (T082); o antiforgery é validado aqui
/// logo depois da leitura, sempre que o formulário pôde ser lido.
/// </summary>
[IgnoreAntiforgeryToken]
internal sealed partial class IndexModel(
    IGravadorDestino gravador,
    IEscritorAuditoria auditoria,
    IOptions<RecebimentoOptions> recebimento,
    LimitadorConcorrencia limitador,
    IAntiforgery antiforgery,
    ILogger<IndexModel> logger) : PageModel
{
    /// <summary><c>status_detalhado</c> da recusa por antiforgery (só telemetria; não é código de resposta da API).</summary>
    private const string StatusAntiforgeryInvalido = "ANTIFORGERY_INVALIDO";

    public string? Aviso { get; private set; }

    public string? Mensagem { get; private set; }

    public bool Sucesso { get; private set; }

    public string? NomeSelecionado { get; private set; }

    public void OnGet() => Aviso = TempData["Aviso"] as string;

    public async Task<IActionResult> OnPostAsync()
    {
        // Princípio IV (T107): o span raiz cobre todo o POST, inclusive recusas e falhas.
        var processo = new ProcessoUpload { Inicio = Stopwatch.GetTimestamp() };
        using var atividade = Instrumentacao.IniciarRaiz("recebimento.upload", ActivityKind.Server);
        atividade?.SetTag(Instrumentacao.Atributos.Canal, "upload");
        CorrelacaoRequisicao.Definir(HttpContext, atividade);
        try
        {
            return await ProcessarPostAsync(processo, atividade);
        }
        catch (Exception)
        {
            // FR-031 (T100): todo upload que termina em exceção inesperada (cliente desistiu, falha imprevista) deixa uma
            // linha FALHA em melhor esforço antes de a exceção seguir para o tratamento global.
            if (!processo.Auditado)
            {
                await AuditarMelhorEsforcoAsync(LinhaAuditoria.Upload(User.Identity?.Name, processo.Nome, null, ResultadoRecebimento.Falha));
            }

            if (!processo.TelemetriaRegistrada)
            {
                RegistrarTelemetria(processo, atividade, ResultadoRecebimento.Falha, CodigosRecebimento.ErroInterno, null);
            }

            throw;
        }
    }

    private async Task<IActionResult> ProcessarPostAsync(ProcessoUpload processo, Activity? atividade)
    {
        if (!Request.HasFormContentType)
        {
            // Sem formulário não há token antiforgery: mesma recusa do antiforgery, sem exceção de leitura (T099).
            return await RecusarAntiforgeryAsync(processo, atividade);
        }

        IFormCollection? formulario = null;
        (ResultadoRecebimento, string?, string?, string?)? falhaLeitura = null;
        try
        {
            // O prazo de leitura foi aplicado ao corpo no pipeline das páginas (Aplicacao.ConfigurarPipeline, T123).
            formulario = await Request.ReadFormAsync(HttpContext.RequestAborted);
        }
        catch (Exception excecao) when (LimitesFormulario.EsgotouPrazo(excecao))
        {
            falhaLeitura = (ResultadoRecebimento.Indisponivel, CodigosRecebimento.Sobrecarga, null, null);
        }
        catch (Exception excecao) when (LimitesFormulario.ExcedeuTamanho(excecao))
        {
            // Nada foi gravado; o antiforgery não pode ser lido, mas a sessão (cookie SameSite=Strict) já foi exigida.
            falhaLeitura = (ResultadoRecebimento.GrandeDemais, CodigosRecebimento.LimiteExcedido, null, null);
        }
        catch (Exception excecao) when (LimitesFormulario.FalhaDeLeitura(excecao, HttpContext.RequestAborted))
        {
            falhaLeitura = (ResultadoRecebimento.Invalido, CodigosRecebimento.FormularioInvalido, null, "formulário inválido");
        }

        if (formulario is not null && !await antiforgery.IsRequestValidAsync(HttpContext))
        {
            return await RecusarAntiforgeryAsync(processo, atividade);
        }

        var arquivo = formulario?.Files.GetFile("Arquivo");
        var correlacao = atividade?.TraceId.ToHexString() ?? HttpContext.TraceIdentifier;
        var usuario = User.Identity?.Name;
        var nome = arquivo is null ? null : Path.GetFileName(arquivo.FileName);
        NomeSelecionado = nome;
        processo.Nome = nome;

        var (resultado, codigo, sha256, motivo) = falhaLeitura ?? await ProcessarAsync(arquivo, nome);
        try
        {
            processo.Auditado = true;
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
        RegistrarTelemetria(processo, atividade, resultado, codigo, sha256);
        return Page();
    }

    /// <summary>Resultado do POST no span raiz, nas métricas do canal <c>upload</c> e no log (uma vez por POST).</summary>
    private void RegistrarTelemetria(
        ProcessoUpload processo, Activity? atividade, ResultadoRecebimento resultado, string? codigo, string? sha256)
    {
        processo.TelemetriaRegistrada = true;
        var nomeAuditoria = EscritorAuditoria.Sanitizar(processo.Nome);
        atividade?.SetTag(Instrumentacao.Atributos.Arquivo, nomeAuditoria);
        atividade?.SetTag(Instrumentacao.Atributos.Resultado, Instrumentacao.Classe(resultado.StatusHttp()));
        atividade?.SetTag(Instrumentacao.Atributos.StatusDetalhado, codigo ?? resultado.Texto());
        if (sha256 is not null)
        {
            atividade?.SetTag(Instrumentacao.Atributos.ChaveIdempotencia, sha256);
        }

        var tags = new TagList { { Instrumentacao.Atributos.Canal, "upload" }, { Instrumentacao.Atributos.Resultado, resultado.Texto() } };
        Instrumentacao.Recebimentos.Add(1, tags);
        Instrumentacao.DuracaoRecebimento.Record(Stopwatch.GetElapsedTime(processo.Inicio).TotalMilliseconds, tags);
        LogUpload(logger, nomeAuditoria, resultado.Texto(), codigo);
    }

    /// <summary>
    /// Antiforgery ausente ou inválido (inclusive POST sem formulário): 400 sem efeito no destino, com a tentativa do
    /// usuário autenticado auditada em melhor esforço (T101, SC-007a).
    /// </summary>
    private async Task<IActionResult> RecusarAntiforgeryAsync(ProcessoUpload processo, Activity? atividade)
    {
        processo.Auditado = true;
        await AuditarMelhorEsforcoAsync(LinhaAuditoria.Upload(User.Identity?.Name, null, null, ResultadoRecebimento.Invalido));
        RegistrarTelemetria(processo, atividade, ResultadoRecebimento.Invalido, StatusAntiforgeryInvalido, null);
        return BadRequest();
    }

    private async Task AuditarMelhorEsforcoAsync(LinhaAuditoria linha)
    {
        try
        {
            await auditoria.RegistrarAsync(linha, CancellationToken.None);
        }
        catch (Exception excecao) when (excecao is IOException or UnauthorizedAccessException)
        {
            LogAuditoria(logger, excecao.GetType().Name);
        }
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
        if (vaga is null)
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

    /// <summary>Estado do POST para a auditoria de melhor esforço de uma exceção inesperada.</summary>
    private sealed class ProcessoUpload
    {
        public long Inicio { get; init; }

        public string? Nome { get; set; }

        public bool Auditado { get; set; }

        public bool TelemetriaRegistrada { get; set; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Upload de {Arquivo}: {Resultado} ({Codigo}).")]
    private static partial void LogUpload(ILogger logger, string arquivo, string resultado, string? codigo);

    [LoggerMessage(Level = LogLevel.Error, Message = "Auditoria do upload indisponível ({TipoExcecao}).")]
    private static partial void LogAuditoria(ILogger logger, string tipoExcecao);
}
