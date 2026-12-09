namespace CampusConnect.Models;

public static class CampusOptions
{
    public static readonly IReadOnlyList<string> Cidades =
    [
        "ITAOCARA",
        "CAMBUCI",
        "PORTELA"
    ];

    public static readonly IReadOnlyList<string> Instituicoes =
    [
        "UENF",
        "UNIVERSO",
        "IFF CENTRO",
        "IFF GUARUS",
        "UFF",
        "UCAM(CÂNDIDO MENDES)",
        "UNIFLU1",
        "UNIFLU2",
        "IPE",
        "ISECENSA",
        "FMC",
        "ESTÁCIO",
        "OUTRA"
    ];

    public static bool IsValidCidade(string? cidade) =>
        !string.IsNullOrWhiteSpace(cidade) &&
        Cidades.Any(c => string.Equals(c, cidade.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsValidInstituicao(string? instituicao) =>
        !string.IsNullOrWhiteSpace(instituicao) &&
        Instituicoes.Any(i => string.Equals(i, instituicao.Trim(), StringComparison.OrdinalIgnoreCase));

    public static bool IsValidRota(string? rota, TransportSettings settings) =>
        !string.IsNullOrWhiteSpace(rota) &&
        settings.GetEffectiveReturnRoutes()
            .Any(r => string.Equals(r.RouteName, rota.Trim(), StringComparison.OrdinalIgnoreCase));
}
