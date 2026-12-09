# Space Weather Telemetry (MVP)

Monitoramento de clima espacial e objetos próximos à Terra em **ASP.NET Core 11 / C# 15**.
O back-end ingere dados da NASA (DONKI `CME`, `GST`, `FLR` e NeoWs `feed`/`lookup`), avalia severidade com regras de domínio,
persiste histórico/alertas e empurra **apenas deltas** via SignalR para um painel em tempo real. O navegador nunca chama a NASA e não faz polling.

```
NASA api.nasa.gov ──► Workers (BackgroundService) ──► Domínio (regras + eventos) ──► SQLite (eventos, snapshots, alertas, checkpoints, outbox)
                       Polly: timeout/retry+jitter/CB                                    │  mesma transação
                                                                                           ▼
                        Painel ◄── SignalR SpaceWeatherHub ◄── Consumidor ◄── Bus (InProcess | RabbitMQ) ◄── OutboxDispatcher
```

## Como rodar

Pré-requisito: [.NET SDK 11](https://dotnet.microsoft.com/download/dotnet/11.0).

```bash
dotnet run --project src/SpaceWeather.Api          # Development usa Nasa:ApiKey=DEMO_KEY
# abra http://localhost:5097
```

A chave **nunca** fica no código. Em `appsettings.json` ela é vazia; o ambiente Development usa `DEMO_KEY`.
Para usar sua chave (grátis em https://api.nasa.gov):

```bash
dotnet user-secrets --project src/SpaceWeather.Api set Nasa:ApiKey "<sua-chave>"
# ou: export NASA__APIKEY=<sua-chave>
```

> O `DEMO_KEY` permite ~30 req/hora e ~50 req/dia por IP. Com o intervalo padrão (DONKI a cada 30 min = 3 req, NeoWs a cada 3 h)
> o limite diário é atingido em algumas horas; o 429 é tratado (retry com `Retry-After`, circuit breaker, métrica `nasa_rate_limit_hits_total`),
> mas para uso contínuo use uma chave pessoal.

Stack completa (API + RabbitMQ + Aspire Dashboard para traces/métricas OTLP):

```bash
NASA_API_KEY=<sua-chave> docker compose up --build
```

### Sem internet / testes locais

`tools/nasa-stub/stub.py` simula a API da NASA (flare X2.3 + CME direcionada à Terra + Kp 7.67 + NEOs próximos, e revisa a CME após alguns ciclos):

```bash
python3 tools/nasa-stub/stub.py 9099
Nasa__BaseUrl=http://127.0.0.1:9099/ Ingestion__Donki__Interval=00:01:00 dotnet run --project src/SpaceWeather.Api
dotnet test
```

## Estrutura

| Projeto | Conteúdo |
|---|---|
| `SpaceWeather.Domain` | Agregados `SolarEvent` (TPH: `SolarFlare`, `CoronalMassEjection`, `GeomagneticStorm`), `NearEarthObject`, `SpaceWeatherAlert`, `SpaceWeatherCondition`; VOs `RiskLevel`, `FlareClass`, `KpIndex`, `OrbitalApproach`; `SpaceWeatherRiskEngine`; eventos de domínio |
| `SpaceWeather.Application` | DTOs, eventos de integração (union C# 15 `SpaceWeatherIntegrationEvent`), portas (`IDonkiClient`, `INeoWsClient`, `IIntegrationEventBus`, `IRealtimeNotifier`), `AlertPolicy` |
| `SpaceWeather.Infrastructure` | Clientes NASA + anti-corrupção, EF Core/SQLite, ingestão idempotente, outbox, InProcess/RabbitMQ, workers, métricas |
| `SpaceWeather.Api` | Minimal APIs, `SpaceWeatherHub`, OpenTelemetry, painel em `wwwroot` |
| `tests/SpaceWeather.Tests` | 55 testes (VOs, regras, eventos, normalização/hash, janelas, mapeamento NASA, ingestão idempotente em SQLite) |

## Ingestão

- `DonkiIngestionWorker` (padrão 30 min) e `NeoWsIngestionWorker` (padrão 3 h), configuráveis em `Ingestion:*:Interval`.
- Janela DONKI: retoma do último `endDate` processado **menos `OverlapDays` (3)** para capturar revisões retroativas; primeira execução olha `InitialLookbackDays` (14); teto `MaxWindowDays` (30).
- NeoWs: `hoje - OverlapDays` até `+LookAheadDays` (máx. 7 dias, limite do feed). `lookup` enriquece a classe orbital dos objetos de risco ≥ Moderate (máx. `MaxLookupsPerRun` por ciclo, para poupar a cota).
- **Deduplicação idempotente**: chave `(tipo, id externo)` + SHA-256 do JSON normalizado (chaves ordenadas, sem espaços). Mesmo hash ⇒ ignorado; hash novo ⇒ `Revision++`, novo snapshot bruto e reavaliação. Eventos de domínio só saem em **transição** de severidade, então ciclos repetidos não duplicam alertas.
- Falha em um endpoint é registrada no checkpoint (`ConsecutiveFailures`, `LastError`) sem bloquear os demais.

## Regras de risco (padrões em `RiskPolicy`)

| Fonte | Regra |
|---|---|
| FLR | X10+ Critical · X High · M5+ Moderate · resto Low |
| CME | Não direcionada: Low (Moderate se ≥ 2000 km/s) · direcionada à Terra: Moderate; ≥ 1000 km/s ou Kp previsto ≥ 6 High; ≥ 2000 km/s ou Kp previsto ≥ 8 Critical |
| GST | G1 Moderate · G2–G3 High · G4–G5 Critical |
| NEO | < 1 LD + ≥ 15 km/s + PHA/Sentry: Critical · < 1 LD com (rápido, PHA ou ≥ 140 m): High · < 1 LD: Moderate · < 5 LD e PHA/grande: Moderate |
| Composta (72 h) | flare forte (X ou ≥ M5) + CME direcionada + Kp ≥ 7 (observado ou previsto) ⇒ **Critical**; G4+ em curso ⇒ Critical; flare forte + CME direcionada ⇒ High; senão o pior evento individual (limitado a High) |

Eventos de domínio: `CriticalSpaceWeatherDetected`, `HazardousApproachIdentified`, `SolarEventRiskChanged`, `SpaceWeatherConditionChanged`, `SpaceWeatherAlertRaised/Acknowledged`.
O `SaveChangesAsync` do `DbContext` despacha esses eventos, cria os alertas (`AlertPolicy`) e grava os eventos de integração no **outbox na mesma transação**.

## API

| Método | Rota | Filtros |
|---|---|---|
| GET | `/api/v1/telemetry/overview` | — |
| GET | `/api/v1/events/solar` | `type=CME\|GST\|FLR`, `severity` (mínima), `from`, `to`, `page`, `pageSize` |
| GET | `/api/v1/events/neos` | `minRisk`, `hazardousOnly`, `maxLunarDistance`, `from`, `to`, `page`, `pageSize` |
| GET | `/api/v1/alerts` | `level` (mínimo), `acknowledged`, `category`, `from`, `to`, `page`, `pageSize` |
| POST | `/api/v1/alerts/{id}/acknowledge` | body `{ "by": "operador" }` |
| GET | `/health`, `/openapi/v1.json` (Development) | |

## Tempo real

Hub `/hubs/space-weather` (`SpaceWeatherHub`, tipado por `ISpaceWeatherClient`):

- `OnNewAlert(AlertDto)` → grupo `all-telemetry`, e também `critical-alerts` se Critical
- `OnTelemetryUpdated(TelemetryUpdatedIntegrationEvent)` → só os eventos criados/revisados no ciclo + condição composta + checkpoints
- `OnAlertAcknowledged(...)`
- O cliente entra em `all-telemetry` ao conectar (ou escolhe via `?groups=critical-alerts`) e pode chamar `Subscribe`/`Unsubscribe`.

Entrega do outbox é *at-least-once*; o painel deduplica por `id`. Ao reconectar, o painel ressincroniza uma vez via REST.

Transporte: `Messaging:Transport = InProcess` (padrão, `Channel` em memória) ou `RabbitMq` (exchange fanout `space-weather.events`; cada instância da API tem sua fila exclusiva, então todas as instâncias recebem e repassam para os seus clientes SignalR).

## Observabilidade

OpenTelemetry (traces + métricas), exporta via OTLP quando `OTEL_EXPORTER_OTLP_ENDPOINT` está definido (ou console com `Telemetry:ConsoleExporter=true`).

- `nasa_ingest_duration_ms` (histograma, tags `source`, `outcome`)
- `nasa_rate_limit_hits_total` (contador de 429, tag `endpoint`)
- `alerts_emitted_total` (tags `level`, `category`)
- extras: `nasa_ingested_records_total`, `outbox_messages_published_total`
- spans `donki.ingest*`, `neows.ingest` (ActivitySource `SpaceWeather.Ingestion`) + ASP.NET Core/HttpClient. A query string (com `api_key`) é redigida pelo .NET nos spans/logs de HttpClient.

## Limitações conhecidas do MVP / próximos passos

- `EnsureCreated` em vez de migrations; SQLite (trocar por PostgreSQL + migrations para produção).
- O `OutboxDispatcher` assume uma única instância processando o outbox (em multi-instância, usar lock/`FOR UPDATE SKIP LOCKED`).
- Sem autenticação nos endpoints e no hub (o ACK aceita qualquer nome).
