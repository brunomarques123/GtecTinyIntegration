// Guarda o índice {gtin: {nome, preco}} usado pelo endpoint do leitor.
// Fica em memória (rápido) e também salvo em disco (sobrevive a um
// restart da aplicação).
//
// TODO: trocar por um banco de verdade (ex: SQLite/Postgres) quando for
// pra produção - um arquivo JSON funciona bem pra protótipo, mas não
// foi pensado pra alta concorrência.

using System.Collections.Concurrent;
using System.Text.Json;

public class IndiceStore
{
    private readonly string _indexFile = Path.Combine(AppContext.BaseDirectory, "indice_codigo_barras.json");
    private readonly string _stateFile = Path.Combine(AppContext.BaseDirectory, "sync_state.json");

    private readonly ConcurrentDictionary<string, TinyClient.ItemIndice> _indice = new();

    public IndiceStore()
    {
        CarregarDoDisco();
    }

    public int Quantidade => _indice.Count;

    public TinyClient.ItemIndice? Buscar(string gtin) =>
        _indice.TryGetValue(gtin, out var item) ? item : null;

    public void Atualizar(string gtin, TinyClient.ItemIndice item) => _indice[gtin] = item;

    public void SalvarNoDisco()
    {
        var json = JsonSerializer.Serialize(_indice, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_indexFile, json);
    }

    private void CarregarDoDisco()
    {
        if (!File.Exists(_indexFile)) return;

        var json = File.ReadAllText(_indexFile);
        var dados = JsonSerializer.Deserialize<Dictionary<string, TinyClient.ItemIndice>>(json);
        if (dados is null) return;

        foreach (var (gtin, item) in dados)
            _indice[gtin] = item;
    }

    public DateTime? CarregarUltimoSync()
    {
        if (!File.Exists(_stateFile)) return null;
        var estado = JsonSerializer.Deserialize<EstadoSync>(File.ReadAllText(_stateFile));
        return estado?.UltimoSync;
    }

    public void SalvarUltimoSync(DateTime quando)
    {
        var json = JsonSerializer.Serialize(new EstadoSync(quando));
        File.WriteAllText(_stateFile, json);
    }

    private record EstadoSync(DateTime UltimoSync);
}
