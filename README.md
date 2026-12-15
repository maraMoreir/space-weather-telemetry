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

## Telas

Capturas do painel rodando localmente com o simulador da NASA (`tools/nasa-stub`), que gera dados fictícios de um evento crítico.

**Painel completo:** condição composta, índice Kp, flares, CMEs, asteroides, alertas e status da coleta.

![Painel completo](docs/screenshots/painel.png)

**Asteroides passando perto da Terra:** cada ponto é um asteroide; quanto mais à esquerda, mais perto. Ao passar o mouse aparecem os detalhes.

![Régua de proximidade dos asteroides](docs/screenshots/proximidade-asteroides.png)

**Alertas em tempo real:** chegam pelo SignalR; um usuário com papel de operador pode reconhecê-los.

![Feed de alertas](docs/screenshots/alertas.png)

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

Pré-requisitos: [.NET SDK 11](https://dotnet.microsoft.com/download/dotnet/11.0) e Docker.

```bash
docker compose up -d postgres keycloak    # PostgreSQL 17 + Keycloak (login) já configurados para desenvolvimento
dotnet run --project src/SpaceWeather.Api # aplica as migrations no startup; Development usa DEMO_KEY
# abra http://localhost:5097
```

No painel, o botão **ENTRAR** leva ao Keycloak de desenvolvimento (http://localhost:8082). Usuários de teste do realm `space-weather`:

| Usuário / senha | Papel | Pode |
|---|---|---|
| `operadora` / `operadora` | `operator` (+ `viewer`) | ver tudo e reconhecer (ACK) alertas |
| `visitante` / `visitante` | `viewer` | ver tudo |

Sem login o painel continua visível (leitura pública por padrão); o ACK exige um usuário `operator`.
Esses usuários e senhas existem só no arquivo de desenvolvimento `deploy/keycloak/space-weather-realm.json`; nunca use em produção.

Sem Keycloak, dá para gerar um token de desenvolvimento com o próprio .NET:
`dotnet user-jwts create --project src/SpaceWeather.Api --role operator --audience swt-api` (o token vai no header `Authorization: Bearer`).

Segredos **nunca** ficam no código: em `appsettings.json` a chave da NASA, a senha do banco e o provedor de identidade são vazios.
O ambiente Development traz apenas valores locais (DEMO_KEY, senha do Postgres local, Keycloak em localhost:8082).
Em qualquer outro ambiente use variáveis de ambiente, user-secrets ou um cofre:

```bash
export NASA__APIKEY=<sua-chave>                                     # grátis em https://api.nasa.gov
export ConnectionStrings__SpaceWeather="Host=...;Database=spaceweather;Username=...;Password=..."
export Authentication__Schemes__Bearer__Authority=https://<seu-idp>/realms/space-weather
export Authentication__Schemes__Bearer__ValidAudiences__0=swt-api
export Security__Dashboard__Authority=https://<seu-idp>/realms/space-weather
```

Stack completa (API + PostgreSQL + Keycloak + RabbitMQ + Aspire Dashboard), painel em http://localhost:5080:

```bash
NASA_API_KEY=<sua-chave> docker compose up --build
```

### Cota da NASA (DEMO_KEY)

O `DEMO_KEY` permite ~30 req/hora e ~50 req/dia por IP. Além do retry/circuit breaker, a API mantém um **orçamento local de requisições**
(`NasaRequestBudget`): com `DEMO_KEY` o padrão é 25/hora e 45/dia (chave pessoal: 900/hora). Chamadas acima do orçamento não são enviadas;
o ciclo é marcado como *skipped* no checkpoint (não conta como falha) e a métrica `nasa_budget_rejections_total` sobe. Se a NASA responder
`X-RateLimit-Remaining: 0`, as chamadas ficam pausadas até a próxima hora. Ajuste em `Nasa:Budget:MaxRequestsPerHour/MaxRequestsPerDay`.

A cota vale só para o NeoWs. Desde o fim de 2026 a NASA serve o DONKI pelo CCMC (`https://ccmc.gsfc.nasa.gov/DONKI-API/`,
configurável em `Nasa:DonkiBaseUrl`), sem chave e fora do `api.nasa.gov`; o antigo `api.nasa.gov/DONKI/...` responde 404.
Se a NASA responder `429 Too Many Requests` mesmo assim, o ciclo também é marcado como *skipped*.
Com chave pessoal, use os padrões de `appsettings.json` (DONKI 30 min, NeoWs 3 h).

### Sem internet / testes locais

`tools/nasa-stub/stub.py` simula a API da NASA (flare X2.3 + CME direcionada à Terra + Kp 7.67 + NEOs próximos, e revisa a CME após alguns ciclos):

```bash
python3 tools/nasa-stub/stub.py 9099
Nasa__BaseUrl=http://127.0.0.1:9099/ Nasa__DonkiBaseUrl=http://127.0.0.1:9099/DONKI-API/ Ingestion__Donki__Interval=00:01:00 dotnet run --project src/SpaceWeather.Api
dotnet test   # testes usam SQLite em memória, não precisam de Docker
```

## Estrutura

```text
space-weather-telemetry/
├── src/
│   ├── SpaceWeather.Domain/            regras de negócio, sem dependência de framework
│   │   ├── SolarEvents/                flares, CMEs e tempestades geomagnéticas
│   │   ├── NearEarthObjects/           asteroides e aproximações da Terra
│   │   ├── Alerts/                     alertas e reconhecimento pelo operador
│   │   ├── Risk/                       motor de risco e condição composta
│   │   ├── ValueObjects/               RiskLevel, FlareClass, KpIndex, OrbitalApproach
│   │   ├── Events/                     eventos de domínio
│   │   └── Common/                     raiz de agregado e eventos base
│   ├── SpaceWeather.Application/       casos de uso e contratos
│   │   ├── Abstractions/               portas (clientes NASA, barramento, tempo real)
│   │   ├── Alerts/                     AlertPolicy: quais eventos viram alerta
│   │   └── Contracts/                  DTOs, eventos de integração e mapeamentos
│   ├── SpaceWeather.Infrastructure/    tudo que fala com o mundo externo
│   │   ├── Nasa/                       clientes DONKI e NeoWs, cota e normalização
│   │   ├── Ingestion/                  workers e serviços de ingestão idempotente
│   │   ├── Persistence/                EF Core, PostgreSQL e migrations
│   │   ├── Messaging/                  outbox, barramento em memória e RabbitMQ
│   │   ├── Coordination/               lock distribuído (advisory lock do Postgres)
│   │   ├── Queries/                    consultas de leitura da API
│   │   ├── Observability/              métricas e traces (OpenTelemetry)
│   │   └── Options/                    configurações tipadas
│   └── SpaceWeather.Api/               host ASP.NET Core
│       ├── Endpoints/                  Minimal APIs (/api/v1)
│       ├── Realtime/                   SpaceWeatherHub (SignalR)
│       ├── Security/                   JWT/OIDC, papéis e CORS
│       └── wwwroot/                    painel (HTML, CSS e JS, sem build)
├── tests/SpaceWeather.Tests/           testes de domínio, infraestrutura e API
├── tools/nasa-stub/                    simulador da NASA para rodar sem internet
├── deploy/
│   ├── keycloak/                       realm de desenvolvimento (usuários de teste)
│   └── vercel/                         build do painel para a Vercel
├── docs/screenshots/                   prints usados neste README
├── docker-compose.yml                  ambiente local completo
├── Dockerfile                          imagem da API
├── render.yaml                         deploy da API no Render
└── vercel.json                         deploy do painel na Vercel
```

O que cada projeto contém:

| Projeto | Conteúdo |
|---|---|
| `SpaceWeather.Domain` | Agregados `SolarEvent` (TPH: `SolarFlare`, `CoronalMassEjection`, `GeomagneticStorm`), `NearEarthObject`, `SpaceWeatherAlert`, `SpaceWeatherCondition`; VOs `RiskLevel`, `FlareClass`, `KpIndex`, `OrbitalApproach`; `SpaceWeatherRiskEngine`; eventos de domínio |
| `SpaceWeather.Application` | DTOs, eventos de integração (union C# 15 `SpaceWeatherIntegrationEvent`), portas (`IDonkiClient`, `INeoWsClient`, `IIntegrationEventBus`, `IRealtimeNotifier`), `AlertPolicy` |
| `SpaceWeather.Infrastructure` | Clientes NASA + anti-corrupção + orçamento de cota, EF Core/PostgreSQL + migrations, ingestão idempotente, outbox, InProcess/RabbitMQ, lock distribuído, workers, métricas |
| `SpaceWeather.Api` | Minimal APIs, `SpaceWeatherHub`, autenticação JWT/OIDC e CORS, OpenTelemetry, painel em `wwwroot` (login OIDC + PKCE) |
| `tests/SpaceWeather.Tests` | 85 testes (VOs, regras, eventos, normalização/hash, janelas, mapeamento NASA, orçamento de cota, locks, ingestão idempotente, autenticação/autorização e CORS da API) |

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
| POST | `/api/v1/alerts/{id}/acknowledge` | exige JWT com papel `operator` (`Authorization: Bearer`); quem reconheceu vem do token (`preferred_username`) |
| GET | `/api/v1/client-config` | público: authority/client id OIDC que o painel usa para o login |
| GET | `/health` (inclui o banco), `/health/live` (sem banco, para pings), `/openapi/v1.json` (Development) | |

## Tempo real

Hub `/hubs/space-weather` (`SpaceWeatherHub`, tipado por `ISpaceWeatherClient`; o JWT vai em `access_token`, aceito só no caminho do hub):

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

**Autenticação: OIDC + JWT Bearer.** A API não guarda usuários nem senhas: ela só valida tokens emitidos por um provedor de identidade
(Keycloak no desenvolvimento; em produção pode ser Keycloak, Entra ID, Auth0, Okta...). A validação confere assinatura (chaves do
`.well-known/openid-configuration` do provedor), emissor, audiência (`swt-api`) e validade, com tolerância de relógio de 30 s.

- Configuração em `Authentication:Schemes:Bearer` (`Authority`, `ValidAudiences`, `ValidIssuers`, `MetadataAddress`), lida pelo próprio ASP.NET Core.
- **Papéis**: `viewer` (ver) e `operator` (ver + ACK). O `RoleClaimsTransformation` entende os formatos mais comuns: `roles`
  (mapper do Keycloak, app roles do Entra ID), `role` (`dotnet user-jwts`), `realm_access.roles` (padrão do Keycloak) e claims
  com namespace terminadas em `/roles` (Auth0, via Action).
- **Audiência no login**: `Security:Dashboard:Audience` (ex.: `swt-api`) é enviada no pedido de login; o Auth0 precisa dela para
  emitir um access token JWT para a API. No Keycloak fica vazia.
- **Políticas**: `operate` (ACK) sempre exige `operator`. `read` (GETs e hub) é pública por padrão; com `Security:RequireAuthForRead=true`
  passa a exigir `viewer` ou `operator`, e o painel redireciona para o login.
- **SignalR**: navegadores não conseguem enviar headers em WebSocket, então o token vai em `access_token`. A API só aceita esse
  parâmetro em `/hubs/*`; na API REST o token precisa estar no header.
- **Painel**: login com **Authorization Code + PKCE** (cliente público `swt-dashboard`, sem segredo no navegador) usando a biblioteca
  `oidc-client-ts`. O token fica em `sessionStorage` (some ao fechar a aba) e vale 5 minutos no realm de exemplo.

**CORS.** Por padrão a API só atende o próprio domínio. Para hospedar o painel numa CDN ou em outro domínio:

1. Copie `src/SpaceWeather.Api/wwwroot` para a CDN e preencha `<meta name="swt-api-base" content="https://api.seudominio.com">` no `index.html`
   (o `deploy/vercel/build.mjs` faz isso a partir da variável `SWT_API_BASE`).
2. Na API, libere a origem do painel: `Cors__AllowedOrigins__0=https://painel.seudominio.com` (lista explícita, sem `*`).
3. No provedor de identidade, cadastre `https://painel.seudominio.com/*` como redirect URI e web origin do cliente `swt-dashboard`.

A política aceita só `GET`/`POST` e os headers `Authorization`, `Content-Type`, `X-Requested-With`, `X-SignalR-User-Agent`, sem
credenciais/cookies (a autenticação é por token), com cache de preflight de 10 min.

## Deploy grátis na nuvem

Arquitetura usada (todos com plano gratuito, sem cartão na maioria):

| Peça | Serviço | Por quê |
|---|---|---|
| API (ingestão, regras, outbox, SignalR) | **Render**, web service Docker (`render.yaml`) | roda o `Dockerfile` do repositório, com HTTPS e WebSocket |
| Banco | **Neon**, PostgreSQL serverless | Postgres de verdade (advisory lock e `SKIP LOCKED` funcionam) |
| Login | **Auth0**, OIDC | emite os JWT que a API valida, com papéis `operator`/`viewer` |
| Painel | **Vercel**, site estático (`vercel.json`) | CDN global; o painel fala com a API por CORS |
| Manter acordado | **UptimeRobot** | o Render grátis dorme após 15 min sem acesso |

Nenhum segredo vai para o git: o `render.yaml` marca as variáveis sensíveis com `sync: false` e o Render pede os valores no painel dele.

### 1. Banco (Neon)

1. Crie um projeto em [neon.com](https://neon.com) (região perto do Render, por exemplo AWS us-east-1 com Render em Virginia/Ohio).
2. Em **Connect**, desligue *Connection pooling* (a ingestão usa advisory lock, que precisa de uma sessão direta) e copie os dados.
3. Monte a connection string no formato do Npgsql (o formato `postgresql://` não serve aqui):
   `Host=ep-xxxx.us-east-1.aws.neon.tech;Database=neondb;Username=neondb_owner;Password=...;SSL Mode=Require;Connection Idle Lifetime=60`

Também dá para usar a URL do Neon direto: a API aceita `DATABASE_URL_UNPOOLED` ou `DATABASE_URL` no formato
`postgresql://usuario:senha@host/banco?sslmode=require` (é o que o `neon deploy` grava no `.env.local`) e converte para o Npgsql,
preferindo a URL sem pooler. Essas variáveis têm prioridade sobre `ConnectionStrings__SpaceWeather`.

As migrations rodam sozinhas no primeiro start da API.

### 2. Login (Auth0)

1. Crie um tenant em [auth0.com](https://auth0.com). O domínio fica algo como `seu-tenant.us.auth0.com`.
2. **Applications → APIs → Create API**: nome `Space Weather API`, *Identifier* `swt-api`, algoritmo RS256.
   Em *Settings*, ligue **Enable RBAC** e **Add Permissions in the Access Token**.
3. **Applications → Create Application → Single Page Application**, nome `SWT Dashboard`. Em *Settings*:
   - *Allowed Callback URLs*, *Allowed Logout URLs* e *Allowed Web Origins*: a URL do painel na Vercel (ex.: `https://space-weather-telemetry.vercel.app/`).
   - Anote o **Client ID** (é público; SPA não tem segredo).
4. **User Management → Roles**: crie `operator` e `viewer` e atribua aos usuários.
5. **Actions → Library → Create Action** (trigger *Login / Post Login*), cole o código abaixo, clique em *Deploy* e arraste a Action para o fluxo de Login:

   ```js
   exports.onExecutePostLogin = async (event, api) => {
     const ns = "https://swt.app";
     const roles = event.authorization?.roles ?? [];
     api.accessToken.setCustomClaim(`${ns}/roles`, roles);
     api.idToken.setCustomClaim(`${ns}/roles`, roles);
     api.accessToken.setCustomClaim(`${ns}/name`, event.user.email ?? event.user.name);
   };
   ```

   A API entende qualquer claim terminada em `/roles` como papéis, e uma terminada em `/name` como o nome de quem deu o ACK.

### 3. API (Render)

1. Em [render.com](https://render.com), **New → Blueprint** e escolha este repositório. O Render lê o `render.yaml` e cria o serviço `swt-api`.
2. Preencha as variáveis pedidas:

   | Variável | Valor |
   |---|---|
   | `ConnectionStrings__SpaceWeather` | a URL **sem pooler** do Neon (`postgresql://...`, o `DATABASE_URL_UNPOOLED`) ou a connection string do passo 1 |
   | `Nasa__ApiKey` | sua chave pessoal de [api.nasa.gov](https://api.nasa.gov) (a DEMO_KEY esgota em poucas horas) |
   | `Authentication__Schemes__Bearer__Authority` | `https://seu-tenant.us.auth0.com/` (com a barra final) |
   | `Security__Dashboard__Authority` | o mesmo valor acima |
   | `Security__Dashboard__ClientId` | o Client ID da SPA do Auth0 |
   | `Cors__AllowedOrigins__0` | a URL do painel na Vercel, sem barra final |

   Enquanto o Auth0 e a Vercel não existem, deixe as quatro últimas em branco: a API sobe com leitura pública e sem login, e você
   preenche depois em *Environment* (o Render faz um novo deploy sozinho).

3. Depois do deploy, confira `https://swt-api-qo6i.onrender.com/health` (banco incluído) e `/api/v1/telemetry/overview`.

### 4. Painel (Vercel)

1. Em [vercel.com](https://vercel.com), **Add New → Project** e importe este repositório. O `vercel.json` já define build e pasta de saída.
2. Em *Environment Variables*, crie `SWT_API_BASE=https://swt-api-qo6i.onrender.com` (a URL do Render).
3. Faça o deploy. O script `deploy/vercel/build.mjs` copia `src/SpaceWeather.Api/wwwroot` para `dist/` e grava essa URL na meta `swt-api-base`.

Se a URL da Vercel mudar, atualize `Cors__AllowedOrigins__0` no Render e as URLs da SPA no Auth0.

### 5. Manter a API acordada (UptimeRobot)

Crie um monitor HTTP em [uptimerobot.com](https://uptimerobot.com) para `https://swt-api-qo6i.onrender.com/health/live` a cada 5 minutos.
Esse endpoint não toca no banco, então o Neon continua podendo "dormir" entre os ciclos de ingestão.

Sem esse monitor, quem abrir o painel depois de 15 min sem acesso vê primeiro a tela de carregamento do próprio Render ("Service waking up"), que não dá para personalizar.
Com o ping a cada 5 min a API não dorme, essa tela deixa de aparecer, e o aviso do painel ("servidor gratuito…") só aparece se o Render reiniciar o serviço.

### Limites do plano grátis e como o projeto se adapta

- **Render**: 750 h/mês por conta, o bastante para um serviço 24 h. Sem o ping, a API dorme e para de ingerir; o primeiro acesso depois disso leva uns 50 s.
  Só uma instância, por isso `Messaging__Transport=InProcess` (RabbitMQ não é necessário).
- **Neon**: 100 CU-hora/mês e 1 GB por projeto; o banco dorme após 5 min sem uso. Para caber nisso, em produção:
  o outbox publica na hora em que algo é salvo (sinal em memória) e só consulta o banco a cada 15 min por segurança
  (`Outbox__PollInterval`), a DONKI roda a cada 1 h e o `/health/live` não abre conexão. Na prática o banco fica acordado poucos minutos por hora.
- **Auth0**: grátis até 25 mil usuários ativos por mês.
- **NASA**: chave pessoal permite 1.000 requisições/hora; o orçamento de cota do projeto continua ativo.

## Execução em várias instâncias

- **Migrations**: EF Core 11 aplica as migrations no startup com lock de migração no banco (ou desative com `Database:MigrateOnStartup=false`
  e rode `dotnet ef database update` / bundle no pipeline).
- **Outbox**: cada instância reivindica lotes com `SELECT ... FOR UPDATE SKIP LOCKED` dentro de uma transação, então a mesma mensagem não é publicada duas vezes.
  Se a publicação falhar, a mensagem ganha uma tentativa por ciclo (no máximo `Outbox:MaxAttempts`), em vez de gastar todas de uma vez.
- **Ingestão**: cada ciclo pega um *advisory lock* do PostgreSQL (`pg_try_advisory_lock`); se outra instância já estiver ingerindo a mesma fonte, o ciclo é pulado. As chaves do lock são fixas (`ingestion:donki`, `ingestion:neows`).
- **Tempo real**: use `Messaging:Transport=RabbitMq`; cada instância tem a sua fila exclusiva na exchange fanout e repassa os eventos para os próprios clientes SignalR.

## Recursos do .NET 11 / C# 15 usados

- **Union types** (`union SpaceWeatherIntegrationEvent`, `union UpsertOutcome`) com `switch` exaustivo.
- **Closed hierarchy** (`closed class SolarEvent`): o compilador garante que os `switch` cobrem CME/GST/FLR.
- **Extension indexer** (`element["campo"]` nos leitores de JSON da NASA) e extension members (mapeamento para DTOs).
- **Argumentos em collection expressions** (`[with(StringComparer.Ordinal), ...]`, `[with(capacity: n)]`).
- ASP.NET Core 11: OpenAPI 3.2, tracing nativo, `ShortCircuit()` no `/health`. Runtime Async ativo por padrão no `net11.0`.

## Melhorias futuras (opcionais)

- Renovação silenciosa do token no painel (refresh token com rotação) para sessões longas de operação.
- Plano pago no Render/Neon para rodar várias instâncias com RabbitMQ e sem o banco dormir.
