// Cliente de integração com a API v3 da Tiny ERP (Olist).
//
// Descoberta importante: a listagem "GET /produtos" já devolve "gtin" e
// "precos" prontos em cada item - NÃO é mais necessário chamar
// "GET /produtos/{id}" pra cada produto. Isso torna a sincronização
// muito mais barata (poucas dezenas de chamadas, em vez de uma por
// produto).
//
// A listagem também aceita "dataAlteracao", permitindo sincronização
// incremental: depois da primeira sincronização completa, só
// perguntamos "o que mudou desde a última vez?".
//
// Limites de requisição por minuto (por conta, não por aplicativo):
// - Básico e Crescer: 60/min (30 de escrita)
// - Essencial e Evoluir: 120/min (60 de escrita)
// - Grande e Potencializar: 240/min (100 de escrita)
//
// TODO: hoje nenhum produto da conta tem variação. Se isso mudar,
// confirme se produtos com variação aparecem como linhas separadas na
// listagem (cada uma com seu próprio gtin) ou se ainda é preciso
// "GET /produtos/{id}" (que tem o array "variacoes") pra esses casos.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;

public class TinyClient
{
    private const string AuthUrl = "https://accounts.tiny.com.br/realms/tiny/protocol/openid-connect/auth";
    private const string TokenUrl = "https://accounts.tiny.com.br/realms/tiny/protocol/openid-connect/token";
    private const string ApiBase = "https://erp.tiny.com.br/public-api/v3";

    // Formato de data/hora aceito pelo parâmetro dataAlteracao (visto
    // no swagger). TODO: confirmar se é fuso horário de Brasília ou UTC.
    public const string TinyDateTimeFormat = "yyyy-MM-dd HH:mm:ss";

    private readonly HttpClient _http;
    private readonly IConfiguration _config;
    private readonly string _tokensFile = Path.Combine(AppContext.BaseDirectory, "tokens.json");

    public TinyClient(IHttpClientFactory httpClientFactory, IConfiguration config)
    {
        _http = httpClientFactory.CreateClient();
        _config = config;
    }

    private string ClientId => _config["Tiny:ClientId"]!;
    private string ClientSecret => _config["Tiny:ClientSecret"]!;
    private string RedirectUri => _config["Tiny:RedirectUri"]!;

    public string BuildAuthorizeUrl(string state)
    {
        var query = new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["response_type"] = "code",
            ["state"] = state,
        };
        var qs = string.Join("&", query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
        return $"{AuthUrl}?{qs}";
    }

    public async Task ExchangeCodeForTokensAsync(string code)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
            ["client_id"] = ClientId,
            ["client_secret"] = ClientSecret,
        };

        var response = await _http.PostAsync(TokenUrl, new FormUrlEncodedContent(form));
        response.EnsureSuccessStatusCode();

        var tokens = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        await SaveTokensAsync(tokens);
    }

    private async Task<JsonNode> RefreshTokensAsync(string refreshToken)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["client_id"] = ClientId,
            ["client_secret"] = ClientSecret,
        };

        var response = await _http.PostAsync(TokenUrl, new FormUrlEncodedContent(form));
        response.EnsureSuccessStatusCode();

        var tokens = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        await SaveTokensAsync(tokens);
        return tokens;
    }

    private async Task SaveTokensAsync(JsonNode tokens)
    {
        tokens["obtained_at"] = JsonValue.Create(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await File.WriteAllTextAsync(_tokensFile, tokens.ToJsonString(new() { WriteIndented = true }));
    }

    private async Task<JsonNode?> LoadTokensAsync()
    {
        if (!File.Exists(_tokensFile)) return null;
        return JsonNode.Parse(await File.ReadAllTextAsync(_tokensFile));
    }

    public async Task<string> GetValidAccessTokenAsync()
    {
        var tokens = await LoadTokensAsync();
        if (tokens is null)
            throw new InvalidOperationException(
                "Nenhum token salvo ainda. Acesse /oauth/start primeiro para autorizar o aplicativo.");

        var expiresIn = (long)(tokens["expires_in"] ?? 0);
        var obtainedAt = (long)(tokens["obtained_at"] ?? 0);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        if (now > obtainedAt + expiresIn - 60)
            tokens = await RefreshTokensAsync((string)tokens["refresh_token"]!);

        return (string)tokens["access_token"]!;
    }

    private async Task<JsonNode> GetAsync(string path, Dictionary<string, string>? queryParams = null)
    {
        var accessToken = await GetValidAccessTokenAsync();
        var url = ApiBase + path;
        if (queryParams is { Count: > 0 })
            url += "?" + string.Join("&", queryParams.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await _http.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException(
                $"Erro 401: o usuário autenticado não tem permissão para acessar '{path}'. " +
                "Confira as Permissões do aplicativo na Tiny.");

        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    /// Lista paginada de produtos. Cada item já vem com 'gtin' e 'precos'.
    /// Use dataAlteracao para buscar só os produtos alterados a partir
    /// daquele momento (sincronização incremental).
    public Task<JsonNode> ListarProdutosAsync(int limit = 100, int offset = 0, string? dataAlteracao = null)
    {
        var query = new Dictionary<string, string>
        {
            ["limit"] = limit.ToString(),
            ["offset"] = offset.ToString(),
        };
        if (!string.IsNullOrEmpty(dataAlteracao))
            query["dataAlteracao"] = dataAlteracao;

        return GetAsync("/produtos", query);
    }

    /// Ficha completa de um produto (mais pesada que o item da listagem):
    /// inclui variacoes, dimensoes, fornecedores etc. Só é necessária se
    /// precisar de algo que não vem na listagem.
    public Task<JsonNode> ObterProdutoAsync(long idProduto) =>
        GetAsync($"/produtos/{idProduto}");

    /// Saldo/disponível de um produto específico (por depósito). Não
    /// existe endpoint para listar o estoque de vários produtos de
    /// uma vez.
    public Task<JsonNode> ObterEstoqueAsync(long idProduto) =>
        GetAsync($"/estoque/{idProduto}");

    public record ItemIndice(string Nome, decimal? Preco);

    /// Extrai {gtin, nome, preco} de um item da listagem GET /produtos.
    /// Devolve null se o item não tiver código de barras cadastrado.
    public static KeyValuePair<string, ItemIndice>? ExtrairItemDeListagem(JsonNode item)
    {
        var gtin = (string?)item["gtin"];
        if (string.IsNullOrEmpty(gtin)) return null;

        return new KeyValuePair<string, ItemIndice>(
            gtin,
            new ItemIndice(
                (string?)item["descricao"] ?? "",
                (decimal?)item["precos"]?["preco"]));
    }
}
