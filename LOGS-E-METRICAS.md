# Logs e métricas

Já vem pronto em `src/Api/Plataforma/` — vocês só escrevem logs e olham no Grafana.

```
pods do módulo ── stdout (JSON, 1 linha por evento) ──► Alloy ──► Loki ─────┐
       │                                                                    ├──► Grafana
       └── GET /metrics (OpenTelemetry, formato Prometheus) ──► Prometheus ─┘   http://grafana.172.17.1.45.nip.io
```

**Grafana:** http://grafana.172.17.1.45.nip.io (rede do escritório, sem login, somente leitura).
Dashboards: **Gow Garage — visão geral** (os 5 módulos) e **Gow Garage — módulo**
(escolha `namespace = financeiro`):
http://grafana.172.17.1.45.nip.io/d/gow-garage-modulo?var-namespace=financeiro

## Formato dos logs (contrato §6)

```json
{"ts":"2026-12-02T14:03:11.123Z","level":"Information","msg":"HTTP GET /api/exemplo 200 12ms",
 "modulo":"financeiro","traceId":"4bf92f...","user":"grupo4",
 "method":"GET","path":"/api/exemplo","route":"/api/exemplo","status":200,"durationMs":12.4}
```

| Campo | Quando |
|---|---|
| `ts` `level` `msg` `modulo` | sempre (`level`: `Debug` `Information` `Warning` `Error` `Fatal`) |
| `traceId` | durante uma requisição (o mesmo em todos os logs dela) |
| `user` | usuário logado (claim `sub`) |
| `method` `path` `route` `status` `durationMs` | uma linha por requisição (exceto `/healthz` e `/metrics`) |
| `exception` | em erro, com stack trace |

Logs do framework só a partir de `Warning`. Requisição com status 5xx sai como `Error`.

### Escrevendo logs

```csharp
app.MapPost("/api/pecas/{id}/baixa", async (int id, BaixaRequest req, ILogger<Program> log, ...) =>
{
    log.LogInformation("Baixa de {Quantidade} na peça {PecaId}", req.Quantidade, id);
    ...
    log.LogWarning("Estoque insuficiente na peça {PecaId}: tem {Atual}, pediu {Pedido}", id, atual, req.Quantidade);
});
```

- Use **`{Propriedade}`** no texto (template), nunca `$"..."` interpolado — o texto fica
  legível no `msg` e a mensagem é agrupável.
- `Information` = aconteceu algo de negócio · `Warning` = esperado mas ruim (estoque,
  outro módulo fora) · `Error` = bug/falha (com a exceção: `log.LogError(ex, "...")`).
- **Nunca** logue senha, token ou connection string.

## Consultas prontas (Grafana → **Explore** → fonte **Loki**)

```logql
{namespace="financeiro"} | json                                    # tudo do módulo
{namespace="financeiro", container="api"} | json | level="Error"   # só erros
{namespace="financeiro"} | json | level=~"Warning|Error"           # avisos e erros
{namespace="financeiro"} | json | status >= 500                    # respostas 5xx
{namespace="financeiro"} | json | durationMs > 500                 # requisições lentas (> 500 ms)
{namespace="financeiro"} | json | user="grupo4"         # o que um usuário fez
{namespace="financeiro"} | json | traceId="<cole aqui>"            # uma requisição inteira
{namespace="financeiro"} |= "Token rejeitado"                      # por que deu 401
sum by (level) (count_over_time({namespace="financeiro"} | json [5m]))   # volume por nível
```

Dica: no Explore, clique numa linha → os campos do JSON aparecem como colunas/filtros.

## Métricas (`/metrics`)

Exposto em `/metrics` (anônimo) na porta `http` — o PodMonitor da plataforma coleta
todo pod com `app.kubernetes.io/part-of: gow-garage`. Para ver o que sai:
https://academy.gowsolucoes.dev/financeiro/metrics

| Métrica | O que é |
|---|---|
| `http_server_request_duration_seconds` (histograma: `_bucket` `_count` `_sum`) | requisições recebidas — labels `http_request_method`, `http_route` (template, ex. `/api/pecas/{id}`), `http_response_status_code` |
| `http_client_request_duration_seconds` | chamadas a outros módulos (`server_address`) |
| `dotnet_gc_*`, `dotnet_process_memory_working_set_bytes`, `dotnet_thread_pool_*` | runtime .NET |

Consultas prontas (Grafana → Explore → **Prometheus**):

```promql
# requisições por segundo, por rota
sum by (http_route) (rate(http_server_request_duration_seconds_count{namespace="financeiro", http_route!~"/healthz|/metrics"}[1m]))

# % de erros 5xx
100 * sum(rate(http_server_request_duration_seconds_count{namespace="financeiro", http_response_status_code=~"5.."}[5m]))
    / sum(rate(http_server_request_duration_seconds_count{namespace="financeiro"}[5m]))

# latência p95 por rota (segundos)
histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{namespace="financeiro", http_route!~"/healthz|/metrics"}[5m])))

# chamadas a outros módulos que falharam ou demoraram
sum by (server_address, http_response_status_code) (rate(http_client_request_duration_seconds_count{namespace="financeiro"}[5m]))

# pods prontos do módulo
sum(kube_deployment_status_replicas_ready{namespace="financeiro"})
```

## Localmente
Os mesmos logs JSON aparecem no terminal do `docker compose up`, e as métricas em
http://localhost:8080/metrics.
