using APICondominio;
using APICondominio.Identidade;

// Comando de manutenção (US6, research R-13): gera a cópia de recuperação da base sem construir o servidor web.
if (args.Length > 0 && string.Equals(args[0], GeradorBaseRecuperacao.Comando, StringComparison.OrdinalIgnoreCase))
{
    return await GeradorBaseRecuperacao.ExecutarAsync(args[1..], Console.Out, Console.Error);
}

await Aplicacao.Criar(args).RunAsync();
return 0;

/// <summary>Ponto de entrada da APICondominio (ADR 0002). A composição fica em <see cref="Aplicacao"/>.</summary>
public partial class Program;
