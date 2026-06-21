// App ASP.NET Core com:
// 1. O fluxo OAuth2 (/oauth/start, /oauth/callback) - rodar uma vez para
//    autorizar o aplicativo.
// 2. Um SyncBackgroundService rodando em segundo plano, sincronizando o
//    catálogo (completo na primeira vez, incremental depois).
// 3. O endpoint que o LEITOR DE CÓDIGO DE BARRAS chama de verdade:
//    GET /produto/{gtin} -> { nome, preco }
//
// Esse endpoint NÃO chama a Tiny - ele lê do IndiceStore em memória,
// que o SyncBackgroundService mantém atualizado. Por isso a resposta é
// instantânea e não consome o limite de requisições da API a cada
// escaneada.
//
// Como usar:
// 1. dotnet restore
// 2. Preencha "Tiny:ClientId" e "Tiny:ClientSecret" no appsettings.json
//    (ou via dotnet user-secrets)
// 3. dotnet run
// 4. Abra http://localhost:5000/oauth/start, faça login e autorize
// 5. Aguarde alguns segundos - o SyncBackgroundService faz a primeira
//    sincronização sozinho
// 6. Teste: http://localhost:5000/produto/{algum gtin que exista}

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHttpClient();
builder.Services.AddSingleton<TinyClient>();
builder.Services.AddSingleton<IndiceStore>();
builder.Services.AddHostedService<SyncBackgroundService>();

var app = builder.Build();

// Fixa a porta em 5000, igual à URL de Redirecionamento cadastrada na
// Tiny. Sem isso, o Visual Studio pode escolher uma porta aleatória
// pra rodar o projeto, e o redirecionamento do OAuth2 vai falhar.
app.Urls.Clear();
app.Urls.Add("http://localhost:5000");

app.MapGet("/", () => Results.Content(
    "Integração GTEC <-> Tiny ERP. <a href=\"/oauth/start\">Clique aqui para autorizar o aplicativo</a>",
    "text/html"));

app.MapGet("/oauth/start", (HttpContext ctx, TinyClient tiny) =>
{
    var state = Guid.NewGuid().ToString("N");
    ctx.Response.Cookies.Append("oauth_state", state, new CookieOptions
    {
        HttpOnly = true,
        MaxAge = TimeSpan.FromMinutes(10),
    });
    return Results.Redirect(tiny.BuildAuthorizeUrl(state));
});

app.MapGet("/oauth/callback", async (HttpContext ctx, TinyClient tiny) =>
{
    var query = ctx.Request.Query;

    if (query.ContainsKey("error"))
        return Results.BadRequest($"A Tiny recusou a autorização: {query["error"]}");

    var expectedState = ctx.Request.Cookies["oauth_state"];
    var receivedState = query["state"].ToString();
    if (string.IsNullOrEmpty(receivedState) || receivedState != expectedState)
        return Results.BadRequest("Estado inválido (possível tentativa de CSRF). Tente novamente.");

    ctx.Response.Cookies.Delete("oauth_state");

    var code = query["code"].ToString();
    if (string.IsNullOrEmpty(code))
        return Results.BadRequest("Nenhum 'code' recebido da Tiny.");

    await tiny.ExchangeCodeForTokensAsync(code);
    return Results.Content("Aplicativo autorizado com sucesso! Os tokens foram salvos.");
});

// Endpoint que o leitor de código de barras chama. Responde a partir do
// índice local - rápido, e não depende da Tiny estar no ar no momento
// exato do escaneamento.
app.MapGet("/produto/{gtin}", (string gtin, IndiceStore store) =>
{
    var item = store.Buscar(gtin);
    if (item is null)
        return Results.NotFound(new { erro = "Produto não encontrado para este código de barras." });

    return Results.Ok(new { nome = item.Nome, preco = item.Preco });
});

app.Run();
