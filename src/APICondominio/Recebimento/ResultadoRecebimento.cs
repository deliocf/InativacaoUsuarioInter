using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text.Json;

namespace APICondominio.Recebimento;

/// <summary>Canal de recebimento: integração (POST com token) ou upload (interface web).</summary>
public enum CanalRecebimento
{
    Integracao,
    Upload,
}

/// <summary>Resultado de um recebimento (data-model §2.2), usado na resposta, na tela, na auditoria e na telemetria.</summary>
public enum ResultadoRecebimento
{
    Criado,
    Identico,
    Invalido,
    NaoAutorizado,
    Conflito,
    GrandeDemais,
    Bloqueado,
    Falha,
    Indisponivel,
}

/// <summary>Códigos de recusa ou falha (contracts/api-arquivos.md).</summary>
public static class CodigosRecebimento
{
    public const string CampoAusente = "CAMPO_AUSENTE";
    public const string DadosVazios = "DADOS_VAZIOS";
    public const string NomeInvalido = "NOME_INVALIDO";
    public const string ExtensaoNaoAceita = "EXTENSAO_NAO_ACEITA";
    public const string FormularioInvalido = "FORMULARIO_INVALIDO";
    public const string HttpsObrigatorio = "HTTPS_OBRIGATORIO";
    public const string TokenInvalido = "TOKEN_INVALIDO";
    public const string Conflito = "CONFLITO";
    public const string LimiteExcedido = "LIMITE_EXCEDIDO";
    public const string OrigemBloqueada = "ORIGEM_BLOQUEADA";
    public const string ErroInterno = "ERRO_INTERNO";
    public const string AuditoriaIndisponivel = "AUDITORIA_INDISPONIVEL";
    public const string DestinoIndisponivel = "DESTINO_INDISPONIVEL";
    public const string Sobrecarga = "SOBRECARGA";

    /// <summary>Mensagens fixas em português, por código (o corpo nunca traz detalhe de exceção).</summary>
    public static string Mensagem(ResultadoRecebimento resultado, string? codigo) => codigo switch
    {
        null when resultado == ResultadoRecebimento.Criado => "Arquivo recebido.",
        null when resultado == ResultadoRecebimento.Identico => "Arquivo já recebido com o mesmo conteúdo; nada foi gravado.",
        CampoAusente => "Campo obrigatório ausente: NomeArquivo, Dados e TokenAcesso são obrigatórios.",
        DadosVazios => "O campo Dados está vazio.",
        NomeInvalido => "Nome de arquivo inválido.",
        ExtensaoNaoAceita => "Extensão não aceita: somente .txt e .json.",
        FormularioInvalido => "Formulário inválido: use multipart/form-data ou application/x-www-form-urlencoded.",
        HttpsObrigatorio => "Use HTTPS.",
        TokenInvalido => "Token de acesso inválido.",
        Conflito => "Já existe um arquivo com esse nome e outro conteúdo aguardando processamento.",
        LimiteExcedido => "Conteúdo acima do limite permitido.",
        OrigemBloqueada => "Muitas tentativas com token inválido. Tente novamente mais tarde.",
        AuditoriaIndisponivel => "Não foi possível registrar o recebimento. Reenvie o arquivo.",
        DestinoIndisponivel => "Destino indisponível no momento. Tente novamente.",
        Sobrecarga => "Servidor ocupado. Tente novamente em instantes.",
        _ => "Erro interno.",
    };
}

/// <summary>Mapeamento do resultado para texto (auditoria e JSON) e para o status HTTP (data-model §2.2).</summary>
public static class ResultadoRecebimentoExtensoes
{
    public static string Texto(this ResultadoRecebimento resultado) => resultado switch
    {
        ResultadoRecebimento.Criado => "CRIADO",
        ResultadoRecebimento.Identico => "IDENTICO",
        ResultadoRecebimento.Invalido => "INVALIDO",
        ResultadoRecebimento.NaoAutorizado => "NAO_AUTORIZADO",
        ResultadoRecebimento.Conflito => "CONFLITO",
        ResultadoRecebimento.GrandeDemais => "GRANDE_DEMAIS",
        ResultadoRecebimento.Bloqueado => "BLOQUEADO",
        ResultadoRecebimento.Falha => "FALHA",
        ResultadoRecebimento.Indisponivel => "INDISPONIVEL",
        _ => throw new ArgumentOutOfRangeException(nameof(resultado)),
    };

    public static int StatusHttp(this ResultadoRecebimento resultado) => resultado switch
    {
        ResultadoRecebimento.Criado => StatusCodes.Status201Created,
        ResultadoRecebimento.Identico => StatusCodes.Status200OK,
        ResultadoRecebimento.Invalido => StatusCodes.Status400BadRequest,
        ResultadoRecebimento.NaoAutorizado => StatusCodes.Status401Unauthorized,
        ResultadoRecebimento.Conflito => StatusCodes.Status409Conflict,
        ResultadoRecebimento.GrandeDemais => StatusCodes.Status413PayloadTooLarge,
        ResultadoRecebimento.Bloqueado => StatusCodes.Status429TooManyRequests,
        ResultadoRecebimento.Falha => StatusCodes.Status500InternalServerError,
        ResultadoRecebimento.Indisponivel => StatusCodes.Status503ServiceUnavailable,
        _ => throw new ArgumentOutOfRangeException(nameof(resultado)),
    };

    /// <summary>Resultados aceitos (o arquivo está no destino com o conteúdo enviado).</summary>
    public static bool Aceito(this ResultadoRecebimento resultado) =>
        resultado is ResultadoRecebimento.Criado or ResultadoRecebimento.Identico;
}

/// <summary>Corpo JSON único das respostas de <c>/api/arquivos</c> (contracts/api-arquivos.md, "Respostas").</summary>
public sealed record RespostaRecebimento(string Resultado, string? Codigo, string? Arquivo, string Mensagem, string Correlacao)
{
    /// <summary>camelCase, com <c>null</c> explícito (o contrato mostra <c>"codigo": null</c>).</summary>
    /// <summary>JSON web; acentos das mensagens saem legíveis (só caracteres sensíveis a HTML continuam escapados).</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    public static RespostaRecebimento Criar(ResultadoRecebimento resultado, string? codigo, string? arquivo, string correlacao) =>
        new(resultado.Texto(), codigo, arquivo, CodigosRecebimento.Mensagem(resultado, codigo), correlacao);
}
