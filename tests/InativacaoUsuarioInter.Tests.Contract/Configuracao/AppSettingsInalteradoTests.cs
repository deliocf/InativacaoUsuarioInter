using System.Security.Cryptography;

namespace InativacaoUsuarioInter.Tests.Contract.Configuracao;

/// <summary>
/// Feature 003, T002 — CA-22 / FR-028: o <c>src/InativacaoUsuarioInter.Service/appsettings.json</c> de desenvolvimento
/// não pode ser editado, reformatado, removido nem mascarado. O arquivo é ignorado pelo Git, então a prova é o SHA-256
/// registrado em 2026-12-18, antes de qualquer mudança da feature.
/// </summary>
public sealed class AppSettingsInalteradoTests
{
    /// <summary>SHA-256 do arquivo registrado antes da feature 003 (specs/003-api-condominio/tasks.md, Path Conventions).</summary>
    public const string HashRegistrado = "674a6bd2da78aff82fffccae9b2108c8c953d5f406a370926594ec5a71b60bc5";

    [Fact]
    public void CA22_appsettings_json_do_servico_continua_identico_ao_registrado()
    {
        var caminho = Path.Combine(RaizRepositorio(), "src", "InativacaoUsuarioInter.Service", "appsettings.json");
        if (!File.Exists(caminho))
        {
            Assert.Skip("appsettings.json local ausente (ignorado pelo Git)");
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(caminho)));

        Assert.Equal(HashRegistrado, hash);
    }

    private static string RaizRepositorio()
    {
        var diretorio = new DirectoryInfo(AppContext.BaseDirectory);
        while (diretorio is not null && !File.Exists(Path.Combine(diretorio.FullName, "global.json")))
        {
            diretorio = diretorio.Parent;
        }

        return diretorio?.FullName ?? throw new InvalidOperationException("Raiz do repositório não encontrada.");
    }
}
