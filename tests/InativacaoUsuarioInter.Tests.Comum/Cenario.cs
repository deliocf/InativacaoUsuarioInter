using InativacaoUsuarioInter.Service.Ciclo;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace InativacaoUsuarioInter.Tests.Comum;

/// <summary>
/// Cenário de integração: banco isolado com a réplica de CHMain + diretórios temporários + serviços montados
/// pela raiz de composição real. <see cref="ReiniciarAsync"/> simula o reinício do serviço (novo container DI
/// sobre o mesmo diretório de estado e as mesmas pastas).
/// </summary>
public sealed class Cenario : IAsyncDisposable
{
    private readonly Action<IServiceCollection>? _ajustarServicos;

    private Cenario(BancoTeste banco, AmbienteTeste ambiente, Action<IServiceCollection>? ajustarServicos, ApiCondominioFixture? api)
    {
        Banco = banco;
        Ambiente = ambiente;
        Api = api;
        _ajustarServicos = ajustarServicos;
        Servicos = ambiente.CriarServicos(ajustarServicos);
    }

    public BancoTeste Banco { get; }

    public AmbienteTeste Ambiente { get; }

    public ServiceProvider Servicos { get; private set; }

    /// <summary>APICondominio real usada pelo Inter (feature 003), quando o cenário foi criado com <c>comApi</c>.</summary>
    public ApiCondominioFixture? Api { get; }

    /// <summary>A API do cenário (falha se o cenário foi criado sem ela).</summary>
    public ApiCondominioFixture ApiObrigatoria => Api ?? throw new InvalidOperationException("Cenário criado sem comApi.");

    public static async Task<Cenario> CriarAsync(
        SqlServerFixture sql,
        string instancia = "Inter",
        Action<AmbienteTeste>? ajustarAmbiente = null,
        Action<IServiceCollection>? ajustarServicos = null,
        Func<BancoTeste, string>? conexao = null,
        CancellationToken cancelamento = default,
        bool comApi = false,
        Func<AmbienteTeste, string>? inputFolderApi = null,
        IReadOnlyDictionary<string, string?>? configuracaoApi = null)
    {
        ArgumentNullException.ThrowIfNull(sql);
        var banco = await sql.CriarBancoAsync(cancelamento);
        var ambiente = AmbienteTeste.Criar(conexao?.Invoke(banco) ?? banco.StringConexao, instancia);
        ApiCondominioFixture? api = null;
        if (comApi)
        {
            // Feature 003: o Inter entrega pela APICondominio real; a configuração é lida ao montar os serviços.
            api = await ApiCondominioFixture.IniciarAsync(inputFolderApi?.Invoke(ambiente), configuracaoApi, cancelamento);
            ambiente.UsarApi(api);
        }

        ajustarAmbiente?.Invoke(ambiente);
        return new Cenario(banco, ambiente, ajustarServicos, api);
    }

    public T Obter<T>()
        where T : notnull => Servicos.GetRequiredService<T>();

    public Task<ResumoCiclo> CicloAsync(CancellationToken cancelamento = default) =>
        Obter<IOrquestradorCiclo>().ExecutarCicloAsync(cancelamento);

    /// <summary>Descarta os serviços e cria novos sobre o mesmo estado (reinício do processo).</summary>
    public async Task ReiniciarAsync(Action<IServiceCollection>? ajustarServicos = null)
    {
        await Servicos.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Servicos = Ambiente.CriarServicos(ajustarServicos ?? _ajustarServicos);
    }

    public async ValueTask DisposeAsync()
    {
        await Servicos.DisposeAsync();
        if (Api is not null)
        {
            await Api.DisposeAsync();
        }

        Ambiente.Dispose();
    }
}
