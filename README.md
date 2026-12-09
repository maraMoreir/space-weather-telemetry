# Space Weather Telemetry (MVP)

## O que é

O **Space Weather Telemetry** é um painel de monitoramento do **clima espacial**: ele acompanha o que o Sol está fazendo e os
asteroides que passam perto da Terra, decide se isso representa risco e avisa em tempo real.

"Clima espacial" é o efeito da atividade solar sobre a Terra. Explosões e nuvens de partículas lançadas pelo Sol podem causar
apagões de rádio, atrapalhar GPS e satélites, sobrecarregar redes elétricas e produzir auroras. Agências como a NASA registram
esses eventos; este sistema lê esses dados automaticamente, interpreta e transforma em um nível de risco fácil de entender.

### O que ele monitora

| No painel | O que é | Por que importa |
|---|---|---|
| **Flares (FLR)** | Explosões de raios-X no Sol, classificadas em A, B, C, M e X (X é a mais forte) | Flares M fortes e X causam apagões de rádio no lado iluminado da Terra em minutos |
| **Ejeções de massa coronal (CME)** | Nuvens de plasma lançadas pelo Sol, com velocidade e previsão de chegada | Se vierem na direção da Terra, chegam em 1 a 3 dias e podem gerar tempestades geomagnéticas |
| **Tempestades geomagnéticas (GST)** | Perturbações no campo magnético da Terra, medidas pelo índice **Kp** (0 a 9, escala G1 a G5 da NOAA) | Kp alto afeta satélites, GPS, comunicações e redes elétricas (e traz auroras) |
| **Objetos próximos da Terra (NEO)** | Asteroides com aproximação nos próximos dias: distância (em distâncias lunares, LD), velocidade e se são considerados potencialmente perigosos (PHA) | Mostra quais passam mais perto e mais rápido. Nenhum alerta significa impacto; é monitoramento de proximidade |

### O que os níveis de risco significam

- **Low**: atividade normal, nada a fazer.
- **Moderate**: vale acompanhar (ex.: flare M forte, CME vindo na direção da Terra, tempestade G1, asteroide a menos de 1 LD).
- **High**: evento relevante (ex.: flare classe X, CME rápida direcionada à Terra, tempestade G2–G3, asteroide muito próximo e rápido).
- **Critical**: combinação severa (ex.: flare forte + CME direcionada à Terra + Kp alto, tempestade G4+, ou asteroide perigoso, rápido e a menos de 1 LD).

Além do risco de cada evento, o sistema calcula uma **condição composta** (o painel 01) olhando as últimas 72 horas em conjunto.
Quando algo sobe para High ou Critical, ele gera um **alerta**, que aparece na hora no painel e fica no histórico até alguém
da operação **reconhecer (ACK)**.

### Para quem

Para quem quer acompanhar o clima espacial sem ficar lendo dados brutos da NASA: equipes de operação (rádio, satélites, energia)
como exemplo de sala de controle, entusiastas de astronomia e auroras, e como projeto de portfólio de back-end em tempo real.

### Como funciona, em uma frase

Um serviço .NET consulta a NASA periodicamente (DONKI e NeoWs), guarda tudo em banco, aplica as regras de risco e envia ao painel
**apenas o que mudou**, via SignalR. O navegador nunca chama a NASA diretamente e não fica perguntando por atualizações.

## Visão técnica

Monitoramento de clima espacial e objetos próximos à Terra em **ASP.NET Core 11 / C# 15**.
O back-end ingere dados da NASA (DONKI `CME`, `GST`, `FLR` e NeoWs `feed`/`lookup`), avalia severidade com regras de domínio,
persiste histórico/alertas e empurra **apenas deltas** via SignalR para um painel em tempo real.

```
NASA api.nasa.gov ──► Workers (BackgroundService) ──► Domínio (regras + eventos) ──► PostgreSQL (eventos, snapshots, alertas, checkpoints, outbox)
                       Polly + orçamento de cota                                         │  mesma transação
                                                                                           ▼
                        Painel ◄── SignalR SpaceWeatherHub ◄── Consumidor ◄── Bus (InProcess | RabbitMQ) ◄── OutboxDispatcher
```

## Como rodar

Pré-requisitos: [.NET SDK 11](https://dotnet.microsoft.com/download/dotnet/11.0) e Docker (para PostgreSQL/RabbitMQ).

```bash
docker compose up -d postgres            # PostgreSQL 17 com usuário/senha de desenvolvimento
dotnet run --project src/SpaceWeather.Api # aplica as migrations no startup; Development usa DEMO_KEY
# abra http://localhost:5097 — para dar ACK em alertas, informe no campo CHAVE: dev-operator-key-change-me
```

Segredos **nunca** ficam no código: em `appsettings.json` a chave da NASA, a senha do banco e as chaves de API são vazias.
O ambiente Development traz apenas valores de desenvolvimento (DEMO_KEY, senha do Postgres local e uma chave de operador de teste).
Em qualquer outro ambiente use variáveis de ambiente, user-secrets ou um cofre:

```bash
export NASA__APIKEY=<sua-chave>                                     # grátis em https://api.nasa.gov
export ConnectionStrings__SpaceWeather="Host=...;Database=spaceweather;Username=...;Password=..."
export Security__ApiKeys__0__Name=ops Security__ApiKeys__0__Key=<chave-forte> Security__ApiKeys__0__Roles__0=operator
```

Stack completa (API + PostgreSQL + RabbitMQ + Aspire Dashboard):

```bash
OPERATOR_API_KEY=<chave-forte> NASA_API_KEY=<sua-chave> docker compose up --build
```

### Cota da NASA (DEMO_KEY)

O `DEMO_KEY` permite ~30 req/hora e ~50 req/dia por IP. Além do retry/circuit breaker, a API mantém um **orçamento local de requisições**
(`NasaRequestBudget`): com `DEMO_KEY` o padrão é 25/hora e 45/dia (chave pessoal: 900/hora). Chamadas acima do orçamento não são enviadas;
o ciclo é marcado como *skipped* no checkpoint (não conta como falha) e a métrica `nasa_budget_rejections_total` sobe. Se a NASA responder
`X-RateLimit-Remaining: 0`, as chamadas ficam pausadas até a próxima hora. Ajuste em `Nasa:Budget:MaxRequestsPerHour/MaxRequestsPerDay`.

Os intervalos de Development foram ajustados para caber no DEMO_KEY: DONKI a cada 3 h (3 req) e NeoWs a cada 6 h (1 req + até 2 lookups)
≈ 36 req/dia. Com chave pessoal, use os padrões de `appsettings.json` (DONKI 30 min, NeoWs 3 h).

### Sem internet / testes locais

`tools/nasa-stub/stub.py` simula a API da NASA (flare X2.3 + CME direcionada à Terra + Kp 7.67 + NEOs próximos, e revisa a CME após alguns ciclos):

```bash
python3 tools/nasa-stub/stub.py 9099
Nasa__BaseUrl=http://127.0.0.1:9099/ Ingestion__Donki__Interval=00:01:00 dotnet run --project src/SpaceWeather.Api
dotnet test   # testes usam SQLite em memória, não precisam de Docker
```

## Estrutura

| Projeto | Conteúdo |
|---|---|
| `SpaceWeather.Domain` | Agregados `SolarEvent` (TPH: `SolarFlare`, `CoronalMassEjection`, `GeomagneticStorm`), `NearEarthObject`, `SpaceWeatherAlert`, `SpaceWeatherCondition`; VOs `RiskLevel`, `FlareClass`, `KpIndex`, `OrbitalApproach`; `SpaceWeatherRiskEngine`; eventos de domínio |
| `SpaceWeather.Application` | DTOs, eventos de integração (union C# 15 `SpaceWeatherIntegrationEvent`), portas (`IDonkiClient`, `INeoWsClient`, `IIntegrationEventBus`, `IRealtimeNotifier`), `AlertPolicy` |
| `SpaceWeather.Infrastructure` | Clientes NASA + anti-corrupção + orçamento de cota, EF Core/PostgreSQL + migrations, ingestão idempotente, outbox, InProcess/RabbitMQ, lock distribuído, workers, métricas |
| `SpaceWeather.Api` | Minimal APIs, `SpaceWeatherHub`, autenticação por chave de API, OpenTelemetry, painel em `wwwroot` |
| `tests/SpaceWeather.Tests` | 61 testes (VOs, regras, eventos, normalização/hash, janelas, mapeamento NASA, orçamento de cota, locks, ingestão idempotente) |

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
| POST | `/api/v1/alerts/{id}/acknowledge` | exige chave com papel `operator` (header `X-Api-Key`); o autor do ACK vem da chave |
| GET | `/health`, `/openapi/v1.json` (Development) | |

## Tempo real

Hub `/hubs/space-weather` (`SpaceWeatherHub`, tipado por `ISpaceWeatherClient`; com `RequireKeyForRead` a chave vai em `access_token`):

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
- `nasa_budget_rejections_total` (chamadas recusadas localmente pelo orçamento de cota)
- spans `donki.ingest*`, `neows.ingest` (ActivitySource `SpaceWeather.Ingestion`). ASP.NET Core 11, HttpClient e Npgsql emitem traces/métricas
  nativamente (`Microsoft.AspNetCore`, `System.Net.Http`, `System.Runtime`...), então não há pacotes de instrumentação.

## Segurança

Autenticação por chave de API (`X-Api-Key`, comparação em tempo constante), configurada em `Security:ApiKeys` com papéis `viewer`/`operator`.

- `POST /alerts/{id}/acknowledge` sempre exige `operator`.
- `Security:RequireKeyForRead=true` passa a exigir `viewer` ou `operator` para os GETs e para o hub (o painel envia a chave do campo CHAVE,
  guardada só na aba do navegador via `sessionStorage`).

## Execução em várias instâncias

- **Migrations**: EF Core 11 aplica as migrations no startup com lock de migração no banco (ou desative com `Database:MigrateOnStartup=false`
  e rode `dotnet ef database update` / bundle no pipeline).
- **Outbox**: cada instância reivindica lotes com `SELECT ... FOR UPDATE SKIP LOCKED` dentro de uma transação, então a mesma mensagem não é publicada duas vezes.
- **Ingestão**: cada ciclo pega um *advisory lock* do PostgreSQL (`pg_try_advisory_lock`); se outra instância já estiver ingerindo a mesma fonte, o ciclo é pulado.
- **Tempo real**: use `Messaging:Transport=RabbitMq`; cada instância tem a sua fila exclusiva na exchange fanout e repassa os eventos para os próprios clientes SignalR.

## Recursos do .NET 11 / C# 15 usados

- **Union types** (`union SpaceWeatherIntegrationEvent`, `union UpsertOutcome`) com `switch` exaustivo.
- **Closed hierarchy** (`closed class SolarEvent`): o compilador garante que os `switch` cobrem CME/GST/FLR.
- **Extension indexer** (`element["campo"]` nos leitores de JSON da NASA) e extension members (mapeamento para DTOs).
- **Argumentos em collection expressions** (`[with(StringComparer.Ordinal), ...]`, `[with(capacity: n)]`).
- ASP.NET Core 11: OpenAPI 3.2, tracing nativo, `ShortCircuit()` no `/health`. Runtime Async ativo por padrão no `net11.0`.

## Limitações conhecidas / próximos passos

- Chaves de API estáticas; para usuários reais, trocar por OIDC/JWT (o hub já aceita token via `access_token`).
- O painel é servido pela própria API; para CDN/outro domínio, configurar CORS.
