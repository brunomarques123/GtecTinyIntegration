# Integração GTEC <-> Tiny ERP (Olist) API v3 — versão C#

Conecta o buscador de preços GTEC à API v3 da Tiny ERP, somente leitura.
O leitor de código de barras consulta uma base local em memória (rápida),
mantida atualizada em segundo plano por um `BackgroundService`.

> Presumi .NET 8 (LTS) com minimal API. Avise se usar outra versão.

## Antes de rodar

1. **Crie o aplicativo na Tiny** (menu > configurações > aba geral >
   Aplicativos > + novo aplicativo):
   - Nome: algo como "GTEC - Buscador de Preços"
   - URL de Redirecionamento: `http://localhost:5000/oauth/callback`
     (para testes locais)
   - Permissões: marque **Leitura** em **Produtos** (e em **Estoque**
     também, se o leitor for mostrar quantidade disponível)
   - Salve e copie o `Client ID` e `Client Secret` gerados

## Setup

```bash
dotnet restore
```

Preencha `Tiny:ClientId` e `Tiny:ClientSecret` no `appsettings.json`,
ou (recomendado) use `dotnet user-secrets`:

```bash
dotnet user-secrets init
dotnet user-secrets set "Tiny:ClientId" "seu-client-id"
dotnet user-secrets set "Tiny:ClientSecret" "seu-client-secret"
```

## Rodar

```bash
dotnet run
```

Abra `http://localhost:5000/oauth/start`, faça login na Tiny e
autorize (só precisa ser feito uma vez). Alguns segundos depois, o
`SyncBackgroundService` roda sozinho:
- Na primeira vez, sincronização completa (~37 chamadas para os 3.649
  produtos atuais).
- A partir daí, a cada 30s, sincronização incremental usando
  `dataAlteracao` (só busca o que mudou).

## Testar o endpoint do leitor

```bash
curl http://localhost:5000/produto/<um gtin que exista na sua conta>
```

Resposta esperada:
```json
{"nome": "...", "preco": ...}
```

## Indo para produção

- `Tiny:RedirectUri` precisa virar uma URL pública com HTTPS.
- Troque `IndiceStore` (arquivo JSON) por um banco de dados de
  verdade — hoje funciona bem pra protótipo, mas não foi pensado pra
  alta concorrência.
- TODO ainda aberto: confirmar se produtos com variação (cor/tamanho)
  aparecem como linhas separadas na listagem `GET /produtos` (cada uma
  com seu próprio gtin) — hoje sua conta não tem nenhum produto desse
  tipo, então não foi testado.
