// Roda em segundo plano durante toda a vida do app (sem precisar de um
// processo separado, diferente da versão Python que usa sync.py à parte):
// 1. Na primeira vez, faz uma sincronização COMPLETA (pagina o catálogo
//    inteiro - ~37 chamadas para os 3.649 produtos atuais).
// 2. Depois, a cada 30s, faz uma sincronização INCREMENTAL usando o
//    filtro dataAlteracao - só busca o que mudou desde a última vez.

public class SyncBackgroundService : BackgroundService
{
    private static readonly TimeSpan IntervaloIncremental = TimeSpan.FromSeconds(30);
    private const int TamanhoPagina = 100;

    private readonly TinyClient _tiny;
    private readonly IndiceStore _store;
    private readonly ILogger<SyncBackgroundService> _logger;

    public SyncBackgroundService(TinyClient tiny, IndiceStore store, ILogger<SyncBackgroundService> logger)
    {
        _tiny = tiny;
        _store = store;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Dá um tempo pro app subir - e pra você ter feito o /oauth/start
        // manualmente antes da primeira tentativa.
        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

        if (_store.CarregarUltimoSync() is null)
        {
            await TentarAsync(SincronizacaoCompletaAsync, "sincronização completa", stoppingToken);
        }

        using var timer = new PeriodicTimer(IntervaloIncremental);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await TentarAsync(SincronizacaoIncrementalAsync, "sincronização incremental", stoppingToken);
        }
    }

    private async Task TentarAsync(Func<CancellationToken, Task> acao, string nome, CancellationToken ct)
    {
        try
        {
            await acao(ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha na {Nome} - tentando de novo no próximo ciclo.", nome);
        }
    }

    private async Task SincronizacaoCompletaAsync(CancellationToken ct)
    {
        var offset = 0;

        while (true)
        {
            var resultado = await _tiny.ListarProdutosAsync(TamanhoPagina, offset);
            var itens = resultado["itens"]?.AsArray();
            if (itens is null) break;

            foreach (var item in itens)
            {
                if (item is null) continue;
                if (TinyClient.ExtrairItemDeListagem(item) is { } kv)
                    _store.Atualizar(kv.Key, kv.Value);
            }

            var total = (int)(resultado["paginacao"]?["total"] ?? 0);
            offset += TamanhoPagina;
            if (offset >= total) break;
        }

        _store.SalvarNoDisco();
        _store.SalvarUltimoSync(DateTime.Now);
        _logger.LogInformation("Sincronização completa: {Quantidade} códigos de barras indexados.", _store.Quantidade);
    }

    private async Task SincronizacaoIncrementalAsync(CancellationToken ct)
    {
        var desde = _store.CarregarUltimoSync();
        if (desde is null)
        {
            await SincronizacaoCompletaAsync(ct);
            return;
        }

        var agora = DateTime.Now;
        var offset = 0;
        var alterados = 0;

        while (true)
        {
            var resultado = await _tiny.ListarProdutosAsync(
                TamanhoPagina, offset, desde.Value.ToString(TinyClient.TinyDateTimeFormat));
            var itens = resultado["itens"]?.AsArray();
            if (itens is null || itens.Count == 0) break;

            foreach (var item in itens)
            {
                if (item is null) continue;
                if (TinyClient.ExtrairItemDeListagem(item) is { } kv)
                {
                    _store.Atualizar(kv.Key, kv.Value);
                    alterados++;
                }
            }

            var total = (int)(resultado["paginacao"]?["total"] ?? 0);
            offset += TamanhoPagina;
            if (offset >= total) break;
        }

        _store.SalvarNoDisco();
        _store.SalvarUltimoSync(agora);
        if (alterados > 0)
            _logger.LogInformation("{Alterados} produto(s) atualizado(s).", alterados);
    }
}
