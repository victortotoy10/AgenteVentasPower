# -*- coding: utf-8 -*-
"""
Genera y renderiza los 14 diagramas PlantUML (.puml -> .png) requeridos
por la documentación técnica ABET (DAS y DDS) del proyecto
Agente Inteligente de Ventas y CRM Comercial para Power Electrimk.

Salida:
  - 14 archivos fuente .puml en Docs/diagramas/
  - 14 imágenes .png de alta legibilidad renderizadas vía Kroki API (POST)
"""
from __future__ import annotations

import os
import sys
import time
from pathlib import Path
import requests

OUT_DIR = Path(__file__).resolve().parent
KROKI_URL = "https://kroki.io/plantuml/png"
HEADERS = {
    "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) ABET-Diagram-Builder/1.0",
    "Content-Type": "text/plain; charset=utf-8",
}

COMMON_STYLE = """
skinparam dpi 150
skinparam shadowing false
skinparam backgroundColor #FFFFFF
skinparam defaultFontName "DejaVu Sans"
skinparam defaultFontSize 11
skinparam roundcorner 6
skinparam arrowColor #2C3E50
skinparam arrowThickness 1.3
skinparam noteBackgroundColor #FFF9E6
skinparam noteBorderColor #D4AC0D
"""

DIAGRAMS: dict[str, str] = {
    # =========================================================================
    # DAS — 5 DIAGRAMAS
    # =========================================================================
    "DAS-infraestructura": f"""@startuml
title Diagrama de Infraestructura y Despliegue — Power Electrimk
{COMMON_STYLE}
skinparam nodeBackgroundColor #F4F7FA
skinparam nodeBorderColor #1B4F72
skinparam cloudBackgroundColor #FDF2E9
skinparam cloudBorderColor #AF601A
skinparam databaseBackgroundColor #EAFAF1
skinparam databaseBorderColor #1E8449
skinparam artifactBackgroundColor #EBF5FB
skinparam artifactBorderColor #2874A6

node "Clientes Finales" as clientes {{
  actor "Cliente Técnico\\n(WhatsApp Móvil / Web)" as cli
}}

node "Estación Comercial" as estacion {{
  actor "Asesor Comercial /\\nGerente de Ventas" as adv
  node "Navegador Web\\n(HTTPS TLS 1.3)" as browser
  adv --> browser
}}

cloud "Servicios Externos en la Nube" as ext {{
  node "Meta WhatsApp Cloud API\\ngraph.facebook.com/v20.0" as meta
  node "Google Gemini API\\ngemini-2.5-flash\\n(fallback: gemini-flash-lite-latest)" as gemini
}}

node "AWS EC2 t2.micro — Ubuntu 24.04.5 LTS\\n(1 vCPU, 1 GB RAM, 750 h/mes Free Tier)" as aws {{
  node "Proxy Inverso Nginx\\nCertbot Let's Encrypt (TLS 1.3)\\nPuerto 443 -> Localhost" as nginx {{
    artifact "agente.powerelectrimk.com" as dom_api
    artifact "crm.powerelectrimk.com" as dom_crm
  }}

  node "systemd: agenteventas.service\\nRuntime .NET 8 / Kestrel (:5252)" as dotnet {{
    artifact "AgentePower.dll\\n(API Webhook + IA + QuestPDF)" as api_art
  }}

  node "systemd / PM2: pmk-crm.service\\nNode.js / Next.js 16 (:3000)" as nextjs {{
    artifact "Power ElectriMK CRM\\n(App Router + React 19 + API)" as crm_art
  }}

  database "SQLite 3 (Modo WAL)\\nagente_ventas.db\\n(-wal / -shm)\\n42,087 SKUs | 32 marcas" as sqlite
  folder "Almacenamiento Local\\nproformas/ (*.pdf)\\nmedia/YYYYMM/*.*" as storage
}}

cli <--> meta : Mensajería WhatsApp\\n(Texto, Foto, Audio, PDF/XLSX)
meta --> dom_api : POST /api/whatsapp/webhook\\n(HMAC-SHA256)
dom_api --> api_art : Proxy HTTP :5252
api_art --> meta : POST /messages\\n(Bearer Token TLS 1.3)
api_art <--> gemini : Inferencia HTTPS\\n(JSON / Multimodal)

browser <--> dom_crm : HTTPS TLS 1.3\\n(Cookie HttpOnly pmk_session)
dom_crm --> crm_art : Proxy HTTP :3000

crm_art --> api_art : HTTP Interno (:5252)\\nHeader X-Api-Key
api_art <--> sqlite : Microsoft.Data.Sqlite\\n(WAL, busy_timeout=5000)
crm_art <--> sqlite : better-sqlite3\\n(WAL, busy_timeout=5000)
api_art <--> storage : Lectura/Escritura segura\\n(Traversal Guard)
@enduml
""",

    "DAS-arquitectura-macro": f"""@startuml
title Diagrama de Arquitectura Macro — Componentes (ARQ-01 a ARQ-09)
{COMMON_STYLE}
skinparam componentBackgroundColor #EBF5FB
skinparam componentBorderColor #1B4F72
skinparam packageBackgroundColor #F8F9FA
skinparam packageBorderColor #7F8C8D
skinparam databaseBackgroundColor #EAFAF1
skinparam databaseBorderColor #1E8449

actor "Cliente Técnico\\n(WhatsApp)" as cli
actor "Asesor / Gerente\\n(Web & WhatsApp)" as adv

package "Módulo Web CRM (Next.js 16 — :3000)" as pkg_crm {{
  component "ARQ-07\\nInterfaz Web CRM\\n(Bandeja /, Pipeline /pipeline,\\nProformas /proformas, Cierre,\\nClientes, Analítica, Login)" as arq07
  component "ARQ-08\\nBackend API & Seguridad RBAC CRM\\n(src/proxy.ts, src/lib/auth.ts,\\nsrc/lib/db.ts, src/app/api/*)" as arq08
}}

package "Microservicio AgentePower (.NET 8 — :5252)" as pkg_api {{
  component "ARQ-01\\nGateway HTTP y Seguridad\\n(Program.cs, SecurityService,\\nHMAC-SHA256, RateLimit, Zero-Disk)" as arq01
  component "ARQ-02\\nOrquestación Asíncrona y Workers\\n(WebhookProcessingQueue, QueueWorker,\\nWebhookMessageProcessor, NudgeWorker)" as arq02
  component "ARQ-03\\nMotor IA y RAG Determinista\\n(GeminiAiAgentService,\\nCatalogSynonyms, FTS5 BM25)" as arq03
  component "ARQ-04\\nCompuerta Financiera y PDF\\n(QuotationApprovalService,\\nProformaPdfService / QuestPDF)" as arq04
  component "ARQ-05\\nRelevo Humano y Comandos\\n(HandoffService, BotResumeService,\\nAdvisorCommandService)" as arq05
  component "ARQ-06\\nPersistencia y Media Local\\n(DatabaseService, LocalMediaStorageService)" as arq06
  component "ARQ-09\\nConectores Externos\\n(WhatsAppCloudClient, SDK GoogleAI)" as arq09
}}

database "SQLite WAL Compartida\\nagente_ventas.db\\n+ FTS5 + proformas/ + media/" as db

cloud "Meta WhatsApp\\nCloud API v20+" as meta
cloud "Google Gemini API\\n(2.5 Flash)" as gemini

cli <--> meta
adv <--> meta : Comandos /
adv <--> arq07 : HTTPS

meta --> arq01 : Webhook POST
arq01 --> arq02 : Encola wamid único
arq02 --> arq03 : Texto / Imagen / Audio / Doc
arq02 --> arq05 : Handoff / Comandos /
arq03 --> arq04 : Marcador PROFORMA_BORRADOR
arq04 --> arq09 : Envío PDF aprobado
arq05 --> arq04 : /aprobar, /rechazar
arq05 --> arq09 : Alertas / Respuestas
arq03 <--> arq09 : Inferencia Multimodal

arq03 --> arq06 : Consulta FTS5 / B-Tree
arq04 --> arq06 : CRUD Quotations / History
arq05 --> arq06 : Estado BotActive / Auditoría
arq02 --> arq06 : ChatHistory / Idempotencia
arq06 <--> db

arq07 <--> arq08 : REST / Cookie pmk_session
arq08 <--> db : better-sqlite3 (WAL)
arq08 --> arq01 : HTTP + X-Api-Key\\n(/api/proforma/*, /enviar-media,\\n/resume-bot, /media/*)

arq09 <--> meta : HTTPS Bearer
arq09 <--> gemini : HTTPS API Key
@enduml
""",

    "DAS-arquitectura-micro": f"""@startuml
title Diagrama de Arquitectura Micro — Interfaces DIP/ISP y Puente HTTP Interno
{COMMON_STYLE}
top to bottom direction
skinparam packageBackgroundColor #F8F9FA
skinparam packageBorderColor #566573
skinparam interfaceBackgroundColor #FEF9E7
skinparam interfaceBorderColor #B7950B
skinparam componentBackgroundColor #EBF5FB
skinparam componentBorderColor #21618C
skinparam nodesep 22
skinparam ranksep 34

package "AgentePower (.NET 8) — Inyección de Dependencias (ISP/DIP)" as pkg_api {{
  package "Orquestación" as pkg_orq {{
    component "WebhookMessageProcessor" as wmp
    component "AdvisorCommandService" as acs
    component "HandoffService" as hfs
    component "QuotationApprovalService" as qas
    component "BotResumeService" as brs
  }}

  package "Contratos / Interfaces (ISP)" as pkg_if {{
    interface "ICatalogStore" as icat
    interface "IConversationStore" as iconv
    interface "IQuotationStore" as iquo
    interface "IAdvisorStore" as iadv
    interface "ISecurityService" as isec
    interface "IAiAgentService" as iai
    interface "IProformaPdfService" as ipdf
    interface "IWhatsAppClient" as iwa
    interface "IMediaStorageService" as imed
  }}

  package "Implementaciones Concretas" as pkg_impl {{
    component "DatabaseService" as dbs
    component "SecurityService" as secs
    component "GeminiAiAgentService" as gem
    component "ProformaPdfService" as pdfs
    component "WhatsAppCloudClient" as wac
    component "LocalMediaStorageService" as lms
  }}

  wmp --> acs
  wmp --> hfs
  wmp --> qas
  wmp --> iai
  wmp --> isec
  wmp --> imed
  wmp --> iwa

  acs --> qas
  acs --> brs
  acs --> iadv
  acs --> iconv
  acs --> iquo
  acs --> iwa

  qas --> icat
  qas --> iconv
  qas --> iquo
  qas --> ipdf
  qas --> iwa

  brs --> iconv
  brs --> iai
  brs --> iwa

  gem --> icat
  gem --> iconv
  gem --> iquo
  gem --> isec
  gem --> imed

  icat <|.. dbs
  iconv <|.. dbs
  iquo <|.. dbs
  iadv <|.. dbs
  isec <|.. secs
  iai <|.. gem
  ipdf <|.. pdfs
  iwa <|.. wac
  imed <|.. lms
}}

package "Power ElectriMK CRM (Next.js 16) — Flujo Interno" as pkg_crm {{
  component "src/proxy.ts\\n(Verifica cookie pmk_session)" as prx
  component "src/lib/auth.ts\\n(HMAC-SHA256 / RBAC)" as auth
  component "Route Handlers\\n/api/proforma, /pipeline, /cierre-ventas,\\n/clients, /conversations, /stats" as rh
  component "proforma-server.ts\\nproforma-query.ts\\nproforma-normalize.ts" as plib
  component "src/lib/db.ts\\n(better-sqlite3 WAL)" as crmdb

  prx -right-> auth
  prx --> rh
  rh -right-> auth : resolveCommercialActor()
  rh --> plib
  rh --> crmdb
  plib --> crmdb
}}

pkg_api -[hidden]down-> pkg_crm
pkg_impl -[hidden]down-> prx
rh ..up.> qas : POST /api/proforma/enviar\\n/{{quoteNumber}}/aprobar|anular\\n(Header: X-Api-Key)
rh ..up.> brs : POST /api/conversations/{{num}}/resume-bot
rh ..up.> wac : POST /api/whatsapp/enviar-media
@enduml
""",

    "DAS-entidad-relacion": """@startuml
title Diagrama Entidad-Relación — Base de Datos SQLite WAL Compartida
__COMMON_STYLE__
skinparam entityBackgroundColor #F4F9F4
skinparam entityBorderColor #1E8449
skinparam entityHeaderBackgroundColor #D5F5E3

entity "ProductsCatalog" as pc {
  * Id : INTEGER <<PK>>
  --
  * Code : TEXT <<UNIQUE>>
  * Brand : TEXT
  * BusinessLine : TEXT
  * Family : TEXT
  Series : TEXT
  * Name : TEXT
  Description : TEXT
  TechnicalSpecs : TEXT
  Application : TEXT
  Status : TEXT
  Price : REAL
  Stock : INTEGER
  Unit : TEXT
  SubstituteCode : TEXT
  PriceUpdatedAt : DATETIME
  SearchCount : INTEGER
  LastQueriedAt : DATETIME
}

entity "Products_FTS <<FTS5>>" as fts {
  * rowid : INTEGER <<FK -> ProductsCatalog.Id>>
  --
  Code, Name, Brand, BusinessLine
  Family, Series, Description
  TechnicalSpecs, Application
}

entity "ProductSubstitutes" as ps {
  * Id : INTEGER <<PK>>
  --
  * ProductCode : TEXT <<UQ1>>
  * SubstituteCode : TEXT <<UQ1>>
  RelationType : TEXT
  ApprovalStatus : TEXT
  TechnicalNote : TEXT
  CreatedBy / ReviewedBy : TEXT
  CreatedAt / ReviewedAt : DATETIME
}

entity "ProductSubstituteEvents" as pse {
  * Id : INTEGER <<PK>>
  --
  * SubstituteId : INTEGER <<FK>>
  ProductCode : TEXT
  SubstituteCode : TEXT
  Action : TEXT
  ActorUsername / ActorRole : TEXT
  DetailsJson : TEXT
  CreatedAt : DATETIME
}

entity "ProductSearchAnalytics" as psa {
  * Id : INTEGER <<PK>>
  --
  * ProductCode : TEXT
  * Brand : TEXT
  * Family : TEXT
  Series : TEXT
  * QueryTerm : TEXT
  CustomerNumber : TEXT
  CustomerUuid : TEXT
  CreatedAt : DATETIME
}

entity "Contacts" as ct {
  * Id : INTEGER <<PK>>
  --
  * CustomerNumber : TEXT <<UNIQUE>>
  * Name : TEXT
  Company : TEXT
  ClientRuc / Ruc : TEXT
  ClientCity / City : TEXT
  Email / Address : TEXT
  Channel : TEXT
  Stage : TEXT
  AssignedAdvisor : TEXT
  DealValue : REAL
  UnreadCount : INTEGER
  LostReason : TEXT
  LastMessage : TEXT
  LastMessageAt / ClosedAt : DATETIME
  DeletedAt : DATETIME
}

entity "ConversationSettings" as cs {
  * CustomerNumber : TEXT <<PK, FK>>
  --
  BotActive : INTEGER
  Priority : TEXT
  InternalNotes : TEXT
  HandoffReason : TEXT
  LastNotifiedAt : DATETIME
  InactivityNudgeSent : INTEGER
  ActiveSessionId : TEXT
  ContextResetAt : DATETIME
  ContextResetAfterMessageId : INTEGER
  UpdatedAt : DATETIME
}

entity "ChatHistory" as ch {
  * Id : INTEGER <<PK>>
  --
  * CustomerNumber : TEXT <<FK>>
  * Role : TEXT
  * Message : TEXT
  MediaUrl : TEXT
  MediaType : TEXT
  CreatedAt : DATETIME
}

entity "ProcessedWebhookMessages" as pwm {
  * MessageId : TEXT <<PK>>
  --
  CustomerNumber : TEXT
  ProcessedAt : DATETIME
}

entity "Quotations" as qt {
  * Id : INTEGER <<PK>>
  --
  QuoteNumber : TEXT
  * CustomerNumber : TEXT <<FK>>
  CustomerName : TEXT
  * Status : TEXT
  * ItemsJson : TEXT
  Subtotal / Discount : REAL
  IvaAmount / IvaRate : REAL
  * TotalAmount : REAL
  ValidityDays : INTEGER
  ValidUntil : DATETIME
  ParentQuoteId : INTEGER <<FK>>
  Version : INTEGER
  Origin : TEXT
  AdvisorName : TEXT
  SaleOutcome : TEXT
  SaleClosedAt : DATETIME
  SaleLostReason : TEXT
  SessionId : TEXT
  CreatedAt / UpdatedAt : DATETIME
}

entity "QuotationStatusHistory" as qsh {
  * Id : INTEGER <<PK>>
  --
  * QuotationId : INTEGER <<FK>>
  FromStatus : TEXT
  * ToStatus : TEXT
  * ActorType : TEXT
  * ActorName : TEXT
  ReasonCode : TEXT
  ReasonNote : TEXT
  CreatedAt : DATETIME
}

entity "Advisors" as adv {
  * PhoneNumber : TEXT <<PK>>
  --
  * Name : TEXT
  Role : TEXT
  MaxDiscountPercent : REAL
  IsActive : INTEGER
  CreatedAt : DATETIME
}

entity "CommandAuditLog" as cal {
  * Id : INTEGER <<PK>>
  --
  * AdvisorPhone : TEXT <<FK>>
  AdvisorName / AdvisorRole : TEXT
  * Command : TEXT
  RawText : TEXT
  TargetCustomer : TEXT
  QuoteNumber : TEXT
  Success : INTEGER
  ResultSummary : TEXT
  CreatedAt : DATETIME
}

pc ||--|| fts : "triggers sync"
pc ||--o{ ps : "tiene sustitutos"
ps ||--o{ pse : "audita cambios"
pc ||--o{ psa : "registra demanda"

ct ||--|| cs : "configuración sesión"
ct ||--o{ ch : "historial"
ct ||--o{ qt : "proformas"
qt ||--o{ qsh : "trazabilidad 3 estados"
qt |o--o{ qt : "ParentQuoteId (versiones)"
adv ||--o{ cal : "auditoría comandos"
ct ||--o{ pwm : "idempotencia wamid"
@enduml
""",

    "DAS-control-global-estados": f"""@startuml
title Diagrama de Control Global — Estados de Sesión, Embudo y Proformas
{COMMON_STYLE}
skinparam stateBackgroundColor #EBF5FB
skinparam stateBorderColor #1B4F72
skinparam stateStartColor #1E8449
skinparam stateEndColor #922B21

state "A. Control Conversacional y Embudo Comercial (Contacts + ConversationSettings)" as subA {{
  [*] --> Lead : Primer mensaje WhatsApp
  state "Lead\\n(BotActive = 1)" as Lead
  state "Asesoría Técnica\\n(technical_advice, BotActive = 1)" as Tech
  state "Cotización Solicitada\\n(quote_requested)" as QuoteReq
  state "En Negociación\\n(negotiation, BotActive = 0)" as Neg
  state "Venta Ganada\\n(won)" as Won
  state "Perdida\\n(lost)" as Lost

  Lead --> Tech : RAG devuelve SKUs
  Tech --> QuoteReq : Intención cotización /\\n[[PROFORMA_BORRADOR]]
  Lead --> QuoteReq : Solicita asesor /\\narchivo proyecto
  QuoteReq --> Neg : /aprobar o respuesta\\nasesor CRM (BotActive=0)
  Neg --> Tech : Reactivación Bot\\n(Auto-resume 4h o /bot)
  Neg --> Won : Cierre ganado en\\nCRM /cierre-ventas
  Neg --> Lost : Cierre perdido con\\nmotivo en CRM
  Won --> Lead : Nuevo requerimiento\\n(BotActive=1, conserva historial)
  Lost --> Lead : Nuevo requerimiento\\n(BotActive=1)
}}

state "B. Ciclo de Vida de Proformas — Modelo de 3 Estados (Quotations)" as subB {{
  [*] --> Pendiente : Creación IA (borrador) o\\nAsesor CRM (nueva)
  state "pendiente\\n(Editable / Por aprobar)" as Pendiente
  state "aprobado\\n(Vigente hasta ValidUntil)" as Aprobado
  state "anulado\\n(Estado terminal inmutable)" as Anulado

  Pendiente --> Aprobado : Asesor/Gerente aprueba\\n(precios > 0, tope desc 20%/50%)
  Pendiente --> Anulado : /rechazar o CRM anular\\n(client_not_interested,\\nclient_new_quote,\\npending_abandoned,\\nadvisor_cancelled)
  Aprobado --> Anulado : Job expiración automática\\n(reasonCode = expired)
  Aprobado --> Anulado : Reemisión nueva versión\\n(reasonCode = superseded)
  Aprobado --> Anulado : Anulación manual Gerencia\\n(advisor_cancelled)

  note right of Anulado
    Cada transición inserta una fila
    inmutable en QuotationStatusHistory
    con ActorType, ActorName y ReasonCode.
  end note
}}
@enduml
""",

    # =========================================================================
    # DDS — 9 DIAGRAMAS
    # =========================================================================
    "DDS-clases-backend": f"""@startuml
title Diagrama de Clases — Backend AgentePower (.NET 8)
{COMMON_STYLE}
skinparam classBackgroundColor #F4F8FB
skinparam classBorderColor #1B4F72
skinparam classHeaderBackgroundColor #D6EAF8

class AgentOptions {{
  + VerifyToken : string
  + MetaAppSecret : string
  + GeminiModelId : string
  + GeminiFallbackModelId : string
  + AdvisorMaxDiscountPercent : double
  + SupervisorMaxDiscountPercent : double
  + ProformaValidityDays : int
  + IsAuthorizedInternalRequest(req) : bool
  + IsValidVerifyToken(token) : bool
  + ShouldUseThinkingMode(text, media, doc) : bool
  + NormalizeEcuadorPhone(raw) : string
}}

class DatabaseService {{
  - _connectionString : string
  + GetProductByCodeAsync(code) : Task<ProductRecord?>
  + SearchProductsAsync(query, limit, customer) : Task<List<ProductRecord>>
  + TryMarkMessageProcessedAsync(wamid, num) : Task<bool>
  + GetConversationStateAsync(num) : Task<ConversationState>
  + SetConversationStateAsync(...) : Task
  + CreateQuotationRecordAsync(...) : Task<(int, string)>
  + TryTransitionQuotationStatusAsync(...) : Task<bool>
  + CancelQuotationAsync(...) : Task<QuotationCancelStoreResult>
  + ExpireOverdueQuotationsAsync() : Task<int>
  + RecalculateOpenDealValueAsync(num) : Task<double>
  + GetAuthorizedAdvisorAsync(phone) : Task<AdvisorProfile?>
  + RecordCommandAuditAsync(...) : Task
}}

class SecurityService {{
  - _sessions : ConcurrentDictionary<string, SecuritySessionState>
  + ValidateMetaSignature(bytes, sig, secret, dev) : bool
  + GenerateCanaryToken() : string
  + IsCustomerBlocked(num) : bool
  + ValidateInput(num, text) : SecurityInputResult
  + ValidateOutput(num, out, canary) : SecurityOutputResult
  + ValidatePdfDocument(name, bytes) : SecurityDocumentResult
  + ValidateAndExtractSpreadsheet(name, bytes, mime) : SecurityDocumentResult
}}

class GeminiAiAgentService {{
  + AskGeminiAsync(num, text, media, mime, doc) : Task<string>
  + GenerateResumeReplyAsync(num, forceFollowup) : Task<(string, string?)>
  - LoadContextImagesAsync(...) : Task<List<VisualContextImage>>
  - RetrieveRelevantProductsAsync(...) : Task
  - BuildGroundedUserPrompt(...) : string
  - BuildSystemInstruction(...) : string
  - InvokeGeminiWithTimeoutAsync(...) : Task
}}

class ProformaPdfService {{
  + CalculateTotals(items, descPct, descFix, incIva, ivaRate) : ProformaTotals
  + GeneratePdf(req, quoteNo, totals) : (byte[], string, string)
  + FormatIvaRate(rate) : string
}}

class QuotationApprovalService {{
  + TryCreatePendingDraftAsync(state, spec, cont) : Task<string?>
  + ApproveAndSendAsync(quoteNo, desc, note, max, advisor, iva) : Task<QuotationActionResult>
  + CancelAsync(quoteNo, reason, note, advisor, actor) : Task<QuotationActionResult>
  + CreateAndRenderAsync(req) : Task<ProformaResult>
}}

class WebhookMessageProcessor {{
  + ProcessAsync(item : WebhookWorkItem) : Task
}}

class WebhookProcessingQueue {{
  - _channel : Channel<WebhookWorkItem>
  + CustomerLocks : ConcurrentDictionary<string, SemaphoreSlim>
  + EnqueueAsync(item) : ValueTask
  + ReadAllAsync(ct) : IAsyncEnumerable<WebhookWorkItem>
}}

class HandoffService {{
  + PauseForDirectHumanRequestAsync(state, msg) : Task
  + EvaluateAndNotifyAsync(state, msg, isDoc, cb) : Task
  + NotifyHumanModeMessageAsync(state, msg) : Task
}}

class AdvisorCommandService {{
  + ExecuteAsync(advisor : AdvisorProfile, rawCmd) : Task
}}

class BotResumeService {{
  + ResumeAsync(num, forceFollowup) : Task<(bool, string, string?)>
}}

class LocalMediaStorageService {{
  + SaveMediaToDiskAsync(bytes, mime, id, name) : Task<(string?, string?)>
  + TryResolveSafeMediaPath(folder, file, out path, out ct) : bool
}}

class WhatsAppCloudClient {{
  + DownloadMediaAsync(mediaId) : Task<(byte[]?, string?)>
  + SendTextAsync(to, text) : Task<bool>
  + SendDocumentAsync(to, bytes, file, caption) : Task<bool>
  + SendImageAsync(to, bytes, file, mime, caption) : Task<bool>
  + SendTemplateAsync(...) : Task<bool>
}}

WebhookProcessingQueue --> WebhookMessageProcessor
WebhookMessageProcessor --> GeminiAiAgentService
WebhookMessageProcessor --> QuotationApprovalService
WebhookMessageProcessor --> AdvisorCommandService
WebhookMessageProcessor --> HandoffService
WebhookMessageProcessor --> SecurityService
WebhookMessageProcessor --> LocalMediaStorageService
WebhookMessageProcessor --> WhatsAppCloudClient
GeminiAiAgentService --> DatabaseService
GeminiAiAgentService --> SecurityService
GeminiAiAgentService --> AgentOptions
QuotationApprovalService --> DatabaseService
QuotationApprovalService --> ProformaPdfService
QuotationApprovalService --> WhatsAppCloudClient
AdvisorCommandService --> QuotationApprovalService
AdvisorCommandService --> BotResumeService
AdvisorCommandService --> WhatsAppCloudClient
BotResumeService --> GeminiAiAgentService
HandoffService --> DatabaseService
HandoffService --> WhatsAppCloudClient
@enduml
""",

    "DDS-clases-crm": f"""@startuml
title Diagrama de Clases y Módulos — Power ElectriMK CRM (Next.js 16 / TypeScript)
{COMMON_STYLE}
skinparam classBackgroundColor #FDF6EC
skinparam classBorderColor #9C640C
skinparam classHeaderBackgroundColor #FDEBD0

class SessionProxy <<src/proxy.ts>> {{
  + proxy(request : NextRequest) : NextResponse
  + PUBLIC_PATHS : Set<string>
}}

class AuthModule <<src/lib/auth.ts>> {{
  + SESSION_COOKIE_NAME : string = "pmk_session"
  + getAuthConfig() : AuthConfig
  + createSessionToken(user) : Promise<token, session>
  + verifySessionToken(token) : Promise<SessionUser?>
  + verifyCredentials(user, pass) : SessionUser?
  + resolveCommercialActor(req) : CommercialActor
  + isAdminRole(role) : boolean
}}

class DatabaseModule <<src/lib/db.ts>> {{
  + db : BetterSqlite3.Database
  + initDatabase() : void
  + recordQuotationStatusChange(db, params) : void
  + recalculateContactOpenDealValue(db, num) : number
  + expireOverdueQuotationsAndRefreshDeals(db, opts) : object
}}

class ProformaServer <<src/lib/proforma-server.ts>> {{
  + getQuotationByNumberOrId(rawKey) : Quotation?
  + getQuotationStatusHistory(id) : Entry[]
  + getParentQuoteSummary(parentId) : object?
  + getCustomerWindow24h(num) : Window24hStatus
}}

class ProformaQuery <<src/lib/proforma-query.ts>> {{
  + executeFlatProformaQuery(params) : ProformaListResponseData
}}

class ProformaNormalize <<src/lib/proforma-normalize.ts>> {{
  + normalizeDocumentStatus(status) : ProformaDocumentStatus
  + normalizeAdvisorName(name) : string
}}

class InboxWorkspace <<components/inbox>> {{
  + ConversationList
  + ChatThread
  + ChatComposer
  + LeadDetailsPanel
  + ProductPickerModal
}}

class ProformasWorkspace <<components/proformas>> {{
  + ProformaEditorPage
  + CancelProformaModal
  + CatalogProductSearchModal
  + HeaderTooltip
}}

class KanbanBoard <<components/pipeline>> {{
  + LeadCard
  + dragDropStageUpdate()
}}

class CierreVentasWorkspace <<components/cierre>> {{
  + listPendingApprovedQuotes()
  + markSaleOutcome(won | lost)
}}

class ClientsWorkspace <<components/clients>> {{
  + ClientFormModal
  + DeleteClientModal
}}

class StatsOverview <<components/dashboard>> {{
  + renderKpiBento()
  + renderStageDistribution()
  + renderAdvisorPerformance()
}}

class "CRM Domain Types" as types <<src/types/crm.ts>> {{
  + Contact
  + Message
  + Product
  + Quotation
  + QuotationStatusHistoryEntry
  + PipelineSummary
  + DashboardStats
}}

SessionProxy --> AuthModule
InboxWorkspace ..> DatabaseModule : "/api/conversations/*"
ProformasWorkspace ..> ProformaQuery : "/api/proforma"
ProformasWorkspace ..> ProformaServer : "/api/proforma/[quoteNumber]"
KanbanBoard ..> DatabaseModule : "/api/pipeline"
CierreVentasWorkspace ..> DatabaseModule : "/api/cierre-ventas"
ClientsWorkspace ..> DatabaseModule : "/api/clients"
StatsOverview ..> DatabaseModule : "/api/stats"
ProformaServer --> DatabaseModule
ProformaQuery --> ProformaNormalize
ProformaQuery --> DatabaseModule
ProformaServer ..> types
InboxWorkspace ..> types
ProformasWorkspace ..> types
KanbanBoard ..> types
@enduml
""",

    "DDS-casos-de-uso": f"""@startuml
title Diagrama de Casos de Uso — Sistema AgentePower + CRM Comercial (CU-001 a CU-012)
left to right direction
{COMMON_STYLE}
skinparam usecaseBackgroundColor #EBF5FB
skinparam usecaseBorderColor #1B4F72
skinparam rectangleBorderColor #566573

actor "Cliente Técnico\\n(WhatsApp)" as cli
actor "Asesor Comercial" as adv
actor "Supervisor /\\nGerente de Ventas" as sup
actor "Sistema Automático\\n(Workers / Jobs)" as sys

rectangle "Sistema Integrado Power Electrimk (AgentePower + CRM Web)" {{
  usecase "CU-001: Consultar catálogo técnico\\ny recibir asesoría con RAG" as cu01
  usecase "CU-002: Procesar imagen, audio\\ny documento de proyecto" as cu02
  usecase "CU-003: Generar proforma borrador\\nPDF determinista" as cu03
  usecase "CU-004: Aprobar, reemitir o anular\\nproforma (CRM / WhatsApp)" as cu04
  usecase "CU-005: Gestionar relevo humano\\n(Handoff y Reactivación IA)" as cu05
  usecase "CU-006: Ejecutar comandos rápidos\\npor WhatsApp (/)" as cu06
  usecase "CU-007: Administrar catálogo,\\nvigencia y sustitutos" as cu07
  usecase "CU-008: Gestionar embudo Kanban\\ny cierre de ventas" as cu08
  usecase "CU-009: Administrar directorio\\nde clientes" as cu09
  usecase "CU-010: Visualizar analítica y\\ntelemetría de demanda" as cu10
  usecase "CU-011: Autenticar y controlar\\nacceso RBAC en CRM" as cu11
  usecase "CU-012: Expirar proformas vencidas\\ny enviar seguimiento" as cu12
}}

cli --> cu01
cli --> cu02
cli --> cu03
cli --> cu05

adv --> cu04
adv --> cu05
adv --> cu06
adv --> cu08
adv --> cu09
adv --> cu11

sup --> cu04
sup --> cu05
sup --> cu06
sup --> cu07
sup --> cu08
sup --> cu09
sup --> cu10
sup --> cu11

sys --> cu12
@enduml
""",

    "DDS-secuencia-CU-001-EE-1": f"""@startuml
title CU-001-EE-1: Consulta Exitosa por Código/Atributos con RAG Determinista
{COMMON_STYLE}
autonumber

actor "Cliente Técnico\\n(WhatsApp)" as cli
participant "Meta Cloud API" as meta
participant "Program.cs\\n(/api/whatsapp/webhook)" as wh
participant "SecurityService" as sec
participant "WebhookProcessingQueue\\n& Worker" as q
participant "GeminiAiAgentService" as gem
participant "DatabaseService\\n(SQLite WAL + FTS5)" as db
participant "Google Gemini API" as llm
participant "WhatsAppCloudClient" as wa

cli -> meta : "Necesito 5 breakers Schneider 1P 16A"
meta -> wh : POST /api/whatsapp/webhook\\n(X-Hub-Signature-256)
wh -> sec : ValidateMetaSignature(bytes, sig, secret)
sec --> wh : true (HMAC válido)
wh -> db : TryMarkMessageProcessedAsync(wamid, num)
db --> wh : true (nuevo mensaje)
wh -> q : EnqueueAsync(WebhookWorkItem)
wh --> meta : 200 OK (inmediato)

q -> gem : AskGeminiAsync(num, texto)
gem -> sec : ValidateInput(num, texto)
sec --> gem : IsSafe = true
gem -> db : SearchProductsAsync(texto, limit=5)
db --> gem : [A9F74116, Acti9 1P 16A, Price>0]
gem -> llm : GenerateContent(SystemPrompt + GroundTruth)
llm --> gem : Respuesta técnica (sin precios)
gem -> sec : ValidateOutput(num, salida, canaryToken)
sec --> gem : CleanText (sin fuga Canary)
gem -> db : SaveMessageAsync(user / model)
gem --> wa : SendTextAsync(num, CleanText)
wa -> meta : POST /messages (Bearer)
meta --> cli : Respuesta verificable (< 4.0 s)
@enduml
""",

    "DDS-secuencia-CU-002-EE-1": f"""@startuml
title CU-002-EE-1: Procesamiento Multimodal Seguro (Imagen / Documento Zero-Disk)
{COMMON_STYLE}
autonumber

actor "Cliente Técnico\\n(WhatsApp)" as cli
participant "WebhookMessageProcessor" as wmp
participant "WhatsAppCloudClient" as wa
participant "SecurityService" as sec
participant "LocalMediaStorageService" as lms
participant "GeminiAiAgentService" as gem
participant "DatabaseService\\n(SQLite FTS5)" as db
participant "Google Gemini API" as llm

cli -> wmp : Envía foto placa EasyPact 50A (caption: "60 amp")\\no archivo lista_materiales.xlsx
wmp -> wa : DownloadMediaAsync(mediaId)
wa --> wmp : byte[] + mimeType

alt Imagen técnica
  wmp -> lms : SaveMediaToDiskAsync(bytes, mime, wamid)
  lms --> wmp : /api/media/YYYYMM/archivo.png
  wmp -> gem : AskGeminiAsync(num, caption, bytes, mime)
  gem -> llm : VisionExtract (identifica serie/amperaje)
  llm --> gem : "Breaker EasyPact 60A"
  gem -> db : SearchProductsAsync("Breaker EasyPact 60A")
  db --> gem : [EZC100N3060]
  gem -> llm : GenerateContent(prompt + imagen + GroundTruth)
  llm --> gem : Respuesta comercial verificada
else Documento Excel (.xlsx / .csv)
  wmp -> sec : ValidateAndExtractSpreadsheet(name, bytes)
  sec --> wmp : IsSafe=true (sin macros, anti-XXE, anti-fórmulas)
  wmp -> lms : SaveMediaToDiskAsync(bytes, mime, wamid, name)
  wmp -> gem : AskGeminiAsync(num, texto, docContext)
end

gem --> wmp : Respuesta sanitizada
wmp -> wa : SendTextAsync(num, respuesta)
wa --> cli : Confirmación técnica / recepción
@enduml
""",

    "DDS-secuencia-CU-003-EE-1": f"""@startuml
title CU-003-EE-1: Generación Determinista de Proforma Borrador PDF
{COMMON_STYLE}
autonumber

actor "Cliente Técnico" as cli
participant "WebhookMessageProcessor" as wmp
participant "GeminiAiAgentService" as gem
participant "QuotationApprovalService" as qas
participant "DatabaseService\\n(SQLite WAL)" as db
participant "ProformaPdfService\\n(QuestPDF)" as pdf
participant "WhatsAppCloudClient" as wa
actor "Asesor Comercial" as adv

cli -> wmp : "A nombre de Constructora Norte,\\nRUC 0993400509001, Guayaquil"
wmp -> gem : AskGeminiAsync(num, texto)
gem --> wmp : Texto limpio + marcador\\n[[PROFORMA_BORRADOR: ITEMS=A9F74116=5 | ...]]
wmp -> qas : TryCreatePendingDraftAsync(state, spec)
qas -> db : GetProductByCodeAsync("A9F74116")
db --> qas : ProductRecord (PVP oficial, unidad)
qas -> pdf : CalculateTotals(items, 0%, IVA 15%)
pdf --> qas : ProformaTotals (cálculo decimal en C#)
qas -> db : CreateQuotationRecordAsync(status="pendiente")
db --> qas : (QuotationId, QuoteNumber="202612000015")
qas -> pdf : GeneratePdf(req, quoteNo, totals)
pdf --> qas : Cotizacion_202612000015.pdf (byte[])
qas -> db : RecalculateOpenDealValueAsync(num)
qas -> wa : SendDocumentAsync(advisorPhone, pdfBytes, caption)
wa --> adv : Borrador PDF + comando /aprobar (NO enviado al cliente)
wmp -> wa : SendTextAsync(num, textoSinEtiqueta)
wa --> cli : Confirmación de registro de proforma
@enduml
""",

    "DDS-secuencia-CU-004-EE-1": f"""@startuml
title CU-004-EE-1: Aprobación y Envío de Proforma Oficial desde CRM
{COMMON_STYLE}
autonumber

actor "Asesor / Gerente" as adv
participant "CRM UI\\n(ProformaEditorPage)" as ui
participant "CRM API\\n(/api/proforma)" as crm_api
participant "AgentePower\\n(/api/proforma/{{no}}/aprobar)" as api
participant "QuotationApprovalService" as qas
participant "ProformaPdfService" as pdf
participant "DatabaseService\\n(SQLite WAL)" as db
participant "WhatsAppCloudClient" as wa
actor "Cliente Técnico" as cli

adv -> ui : Revisa ítems, define IVA 15% y desc. 10%\\nClic en "Aprobar y Enviar"
ui -> crm_api : POST /api/proforma/{{no}}/aprobar\\n(Cookie pmk_session)
crm_api -> crm_api : resolveCommercialActor()\\n(verifica RBAC y tope 20%/50%)
crm_api -> api : POST /api/proforma/{{no}}/aprobar\\n(Header: X-Api-Key)
api -> qas : ApproveAndSendAsync(no, 10%, advisor, 15%)
qas -> db : GetQuotationByNumberAsync(no)
db --> qas : Quotation (status="pendiente", Price>0)
qas -> pdf : CalculateTotals(items, 10%, IVA 15%)
pdf --> qas : ProformaTotals (determinista)
qas -> pdf : GeneratePdf(req, no, totals)
pdf --> qas : PdfBytes actualizados
qas -> db : TryTransitionQuotationStatusAsync("pendiente" -> "aprobado")\\n+ INSERT QuotationStatusHistory
qas -> wa : SendDocumentAsync(customerNum, PdfBytes, caption)
wa --> cli : Entrega PDF oficial Cotizacion_{{no}}.pdf
qas -> db : SetConversationStateAsync(BotActive=false, stage="negotiation")
qas --> api : QuotationActionResult(success=true)
api --> crm_api : 200 OK (dispatchStatus="sent_to_whatsapp")
crm_api --> ui : Toast confirmación + actualización de tabla
@enduml
""",

    "DDS-secuencia-CU-005-EE-1": f"""@startuml
title CU-005-EE-1: Relevo Humano (Handoff), Respuesta CRM y Reactivación IA
{COMMON_STYLE}
autonumber

actor "Cliente Técnico" as cli
participant "HandoffService" as hf
participant "CRM Bandeja\\n(InboxWorkspace)" as inbox
participant "CRM API\\n(/api/conversations/[num])" as capi
participant "AgentePower\\n(BotResumeService)" as brs
participant "GeminiAiAgentService" as gem
participant "DatabaseService\\n(SQLite WAL)" as db
participant "WhatsAppCloudClient" as wa
actor "Asesor Comercial" as adv

cli -> hf : "Necesito crédito a 60 días"
hf -> db : SetConversationStateAsync(BotActive=false, priority="high")
hf -> wa : SendTextAsync(advPhone, alerta + link CRM)
wa --> adv : Notificación inmediata

adv -> inbox : Abre chat en /?chat={{num}} y responde
inbox -> capi : POST /api/conversations/{{num}}
capi -> db : SaveMessageAsync(role="agent") + BotActive=0
capi -> wa : Envía respuesta manual a WhatsApp
wa --> cli : Mensaje del asesor humano

... Más tarde: asesor reactiva Bot IA ...
adv -> inbox : Clic en "Bot Gemini Activo" / "Seguimiento IA"
inbox -> capi : POST /api/conversations/{{num}}/resume-bot
capi -> brs : POST /api/conversations/{{num}}/resume-bot (X-Api-Key)
brs -> db : SetConversationStateAsync(BotActive=true)
brs -> gem : GenerateResumeReplyAsync(num, forceFollowup)
gem -> db : Lee últimos 12 mensajes + <contexto_crm>
gem --> brs : Seguimiento breve citando proforma vigente
brs -> wa : SendTextAsync(num, replyText)
wa --> cli : Seguimiento contextualizado
@enduml
""",

    "DDS-secuencia-CU-008-EE-1": f"""@startuml
title CU-008-EE-1: Autenticación CRM, Embudo Kanban, Cierre de Ventas y Métricas
{COMMON_STYLE}
autonumber

actor "Asesor / Gerente" as adv
participant "SessionProxy\\n(src/proxy.ts)" as prx
participant "AuthModule\\n(src/lib/auth.ts)" as auth
participant "KanbanBoard /\\nCierreVentasWorkspace" as ui
participant "CRM API\\n(/pipeline, /cierre-ventas, /stats)" as api
participant "DatabaseModule\\n(better-sqlite3 WAL)" as db

adv -> prx : GET /pipeline (Cookie pmk_session)
prx -> auth : verifySessionToken(cookie)
auth --> prx : SessionUser válido (HMAC-SHA256)
prx --> ui : Renderiza tablero Kanban

ui -> api : GET /api/pipeline
api -> db : expireOverdueQuotationsAndRefreshDeals()
api -> db : SELECT Contacts + Quotations (Status='aprobado'/'won')
db --> api : Prospectos + tarjetas de ventas ganadas
api --> ui : JSON Pipeline stages + summary

adv -> ui : Registra proforma como "Venta Ganada"\\nen /cierre-ventas
ui -> api : POST /api/cierre-ventas (outcome='won')
api -> auth : resolveCommercialActor(req)
auth --> api : Actor autorizado
api -> db : UPDATE Quotations SET SaleOutcome='won',\\nSaleClosedAt=NOW(), SaleClosedBy=actor
api -> db : recalculateContactOpenDealValue()
api --> ui : 200 OK (estado actualizado)

adv -> ui : Consulta /analytics
ui -> api : GET /api/stats
api -> db : Agrega KPIs reales (embudo, ganadas, cobertura IA)
api --> ui : DashboardStats en tiempo real
@enduml
""",
}


def render_all() -> None:
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    ok = 0
    failed = []
    for name, raw_src in DIAGRAMS.items():
        src = raw_src.replace("__COMMON_STYLE__", COMMON_STYLE)
        puml_path = OUT_DIR / f"{name}.puml"
        png_path = OUT_DIR / f"{name}.png"
        puml_path.write_text(src.strip() + "\n", encoding="utf-8")

        success = False
        last_err = ""
        for attempt in range(1, 4):
            try:
                resp = requests.post(
                    KROKI_URL,
                    data=src.strip().encode("utf-8"),
                    headers=HEADERS,
                    timeout=30,
                )
                if resp.status_code == 200 and resp.content[:4] == b"\x89PNG":
                    png_path.write_bytes(resp.content)
                    print(f"[OK] {name} -> {len(resp.content):,} bytes")
                    ok += 1
                    success = True
                    break
                last_err = f"HTTP {resp.status_code}: {resp.text[:200]}"
            except Exception as exc:
                last_err = str(exc)
            time.sleep(1.5 * attempt)

        if not success:
            print(f"[FAIL] {name}: {last_err}", file=sys.stderr)
            failed.append((name, last_err))

    print(f"\nResumen PlantUML: {ok}/{len(DIAGRAMS)} renderizados correctamente.")
    if failed:
        for n, e in failed:
            print(f"  - {n}: {e}", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    render_all()
