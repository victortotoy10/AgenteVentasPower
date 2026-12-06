# Informe Técnico, Funcional y de Diseño UI/UX: Módulo de Gestión de Proformas (`/proformas`)

**Sistema:** Power ElectriMK CRM (`Next.js 16` + `SQLite`) integrado con `AgentePower` (`.NET 8` + `QuestPDF` + `Google Gemini` + `Meta WhatsApp Cloud API`)  
**Fecha de actualización:** 2026-12-03  
**Ruta principal:** `/proformas` (con redirección permanente desde `/catalog` → `/proformas`)

---

## 1. Resumen Ejecutivo y Propósito del Módulo

El módulo **`/proformas`** reemplaza la antigua página estática de catálogo (`/catalog`) y centraliza todo el ciclo comercial de cotización de **Power ElectriMK S.A.S.** en un único espacio de trabajo operativo.

Su propósito es unificar en un solo flujo visual y auditable los dos orígenes de proformas del negocio:

1. **Proformas generadas automáticamente por el Sistema (`Origin = 'sistema'`):** Borradores creados en tiempo real por el Agente IA (`GeminiAiAgentService` + `QuotationApprovalService`) a partir de conversaciones de WhatsApp, tanto con productos del catálogo como con ítems solicitados fuera de catálogo o pendientes de precio.
2. **Proformas creadas o versionadas manualmente por el Asesor (`Origin = 'asesor'`):** Cotizaciones nuevas construidas desde cero en el CRM, borradores manuales guardados antes de emitir y nuevas versiones editables generadas a partir de proformas previas enviadas o vencidas.

### Inventario de Archivos del Módulo

| Capa | Archivo | Responsabilidad principal |
|---|---|---|
| **Ruta App Router** | `CRM/src/app/proformas/page.tsx` | Punto de entrada de la vista `/proformas` (renderiza `ProformasWorkspace`). |
| **Redirección Legado** | `CRM/src/app/catalog/page.tsx` | Redirige `redirect('/proformas')` para preservar marcadores y enlaces previos. |
| **Workspace UI** | `CRM/src/components/proformas/ProformasWorkspace.tsx` | Cabecera, CTA **`Crear Proforma`**, 4 KPIs clicables, filtros de origen/estado/búsqueda, grilla 3×3 y paginación. |
| **Editor Modal UI** | `CRM/src/components/proformas/ProformaEditorModal.tsx` | Creación, visualización, edición de líneas/datos fiscales, cálculo en vivo, alerta 24h, PDF y emisión WhatsApp. |
| **Buscador Catálogo UI** | `CRM/src/components/proformas/CatalogProductSearchModal.tsx` | Buscador **Opción C** sobre los `42,087` SKUs con multiselección, `AbortController` y alta de ítem libre. |
| **API Proformas CRM** | `CRM/src/app/api/proforma/route.ts` | `GET` paginado/KPIs, `PATCH` de borradores + sincronización PDF, `POST` (`draft`, `pdf`→`render`, `send`→`enviar`). |
| **API Aprobación CRM** | `CRM/src/app/api/proforma/[quoteNumber]/route.ts` | Proxy `POST` de aprobación (`/aprobar`) y rechazo (`/rechazar`) hacia `AgentePower`. |
| **API Catálogo CRM** | `CRM/src/app/api/products/route.ts` | Búsqueda híbrida (`Products_FTS` + `Code COLLATE NOCASE`), `priceMode` y caché de facetas (`TTL 10 min`). |
| **Persistencia SQLite** | `CRM/src/lib/db.ts` · `AgentePower/DatabaseService.cs` | Esquema compartido `Quotations`, `ProductsCatalog`, `Products_FTS`, `Contacts`, índices y modo `WAL`. |
| **Motor Proformas .NET** | `AgentePower/Services/QuotationApprovalService.cs` | Parsing flexible IA, anti-duplicado in-place (`UpdatePendingDraftAsync`), aprobaciones, cierres y bloqueo `$0.00`. |
| **Motor PDF .NET** | `AgentePower/ProformaPdfService.cs` | Cálculo financiero determinista en C# y generación A4 corporativa con `QuestPDF`. |
| **Endpoints HTTP .NET** | `AgentePower/Program.cs` | `/api/proforma/render`, `/api/proforma/enviar`, `/aprobar`, `/rechazar`, descarga PDF y validación ventana 24h. |

---

## 2. Arquitectura General y Flujo de Datos End-to-End

El CRM (`Next.js`) y el motor conversacional (`AgentePower`) operan como servicios independientes que comparten una única base de datos **SQLite en modo `WAL`** (`agente_ventas.db`, `busy_timeout = 5000 ms`) y se comunican por HTTP interno (`127.0.0.1:5252`) autenticado mediante `X-Api-Key`.

```mermaid
flowchart LR
    WA["Cliente WhatsApp"] <--> META["Meta Cloud API v20.0"]
    META <--> AG["AgentePower (.NET 8 :5252)"]
    AG --> GEM["GeminiAiAgentService (RAG + Marcador [[PROFORMA_BORRADOR]])"]
    GEM --> QAS["QuotationApprovalService"]
    QAS --> PDF["ProformaPdfService (QuestPDF A4)"]
    QAS <--> DB[("SQLite Compartido agente_ventas.db (WAL)")]
    CRM["Power ElectriMK CRM (Next.js 16 :3000) /proformas"] <--> DB
    CRM -- "POST render / enviar / aprobar / rechazar (X-Api-Key)" --> AG
```

### Principios Arquitectónicos Clave
1. **Separación de cálculo y generación documental:** Aunque el frontend calcula vistas previas instantáneas para retroalimentación inmediata en React, **todo cálculo financiero oficial persistido al emitir o generar PDF se ejecuta de forma determinista en C#** (`ProformaPdfService.CalculateTotals`).
2. **Renderizado sin efectos secundarios (`/api/proforma/render`):** Descargar un **PDF** o guardar cambios en un borrador (`PATCH`) regenera los bytes/archivo PDF usando `/api/proforma/render`, garantizando **cero inserciones fantasma o duplicadas** en la tabla `Quotations`.
3. **Resiliencia ante cierre de ventana de WhatsApp (24h):** Meta Cloud API acepta documentos libres con `HTTP 200 OK` pero los descarta asíncronamente (`131047`) si el cliente lleva `>= 24h` sin responder. Por ello, `AgentePower` evalúa la antigüedad del último mensaje entrante (`GetLastCustomerMessageAtAsync`), registra los webhooks `statuses: failed` en log y devuelve `windowOpen` + `warning` explícitos al modal del CRM.

---

## 3. Modelo de Datos, Categorías y Lógica de Negocio

### 3.1 Estructura de la tabla `Quotations` y de `ItemsJson`

| Columna | Tipo | Descripción funcional |
|---|---|---|
| `Id` | `INTEGER PK` | Identificador autoincremental. |
| `QuoteNumber` | `TEXT` | Número correlativo `YYYYMM000001` (año+mes Ecuador `UTC-5` + secuencia de 6 dígitos). |
| `CustomerNumber` | `TEXT` | Teléfono WhatsApp normalizado (`593...`) o `'N/A'` en borradores locales sin contacto. |
| `CustomerName` | `TEXT` | Nombre o razón social del cliente. |
| `Status` | `TEXT` | Estado en el ciclo de vida (`draft`, `pending_approval`, `sent`, `rejected`, `expired`, `superseded`, `won`, `lost`). |
| `Origin` | `TEXT` | Categoría estricta de origen: **`'sistema'`** o **`'asesor'`**. |
| `Version` | `INTEGER` | Número de versión de la cotización (`1`, `2`, `3`...). |
| `ParentQuoteId` | `INTEGER` | FK lógica al `Id` de la proforma anterior cuando se emite una nueva versión. |
| `ItemsJson` | `TEXT (JSON)` | Arreglo serializado de líneas cotizadas. |
| `Subtotal` | `REAL` | Subtotal bruto (suma de `quantity * unitPrice` antes de descuento). |
| `Discount` | `REAL` | Valor monetario total descontado en USD. |
| `IvaAmount` | `REAL` | IVA calculado (`15%` sobre `(Subtotal - Discount)` si `includeIva = true`). |
| `TotalAmount` | `REAL` | Monto final de la proforma en USD. |
| `ClientRuc` / `ClientCity` / `ClientAddress` | `TEXT` | Datos fiscales y de envío (`'N/A'` / `'GUAYAQUIL'` por defecto si aún están pendientes). |
| `PaymentTerms` / `DeliveryNote` / `AdvisorName` | `TEXT` | Condiciones comerciales y firma en el PDF. |
| `ValidityDays` / `ValidUntil` | `INTEGER / DATETIME` | Días de vigencia (`1..90`, por defecto `7`) y fecha/hora límite UTC. |
| `PdfPath` | `TEXT` | Ruta relativa del archivo generado (`proformas/Cotizacion_{QuoteNumber}.pdf`). |
| `ClosedAt` / `LostReason` | `DATETIME / TEXT` | Marca temporal de cierre/expiración y motivo de pérdida/rechazo. |

**Estructura de cada objeto dentro de `ItemsJson`:**
```json
{
  "productId": 1024,
  "code": "FDA-015",
  "name": "FUNDA SELLADA 2 USA",
  "brand": "Power ElectriMK",
  "unit": "Mts.",
  "unitPrice": 13.7,
  "quantity": 20,
  "subtotal": 274.0
}
```

### 3.2 Regla Estricta de Categorías: `Sistema` vs. `Asesor`

Para evitar reclasificaciones ambiguas al aprobar o cambiar estados, el origen se determina **exclusivamente** por el campo `Origin`:

- **`Sistema` (`Origin = 'sistema'`):** Asignado únicamente cuando `QuotationApprovalService.TryCreatePendingDraftAsync` crea una proforma automáticamente desde la conversación de WhatsApp con el cliente. Aunque el asesor posteriormente la edite (`PATCH`), complete precios en `$0.00` o la apruebe y envíe, **conserva su categoría `Sistema`**.
- **`Asesor` (`Origin = 'asesor'`):** Asignado únicamente cuando el asesor pulsa **`Crear Proforma`** (`POST action: 'draft'` o `'send'`) o emite una **`Nueva versión editable`** desde una proforma existente (incluso si la proforma padre fue generada originalmente por el `Sistema`).

### 3.3 Máquina de Estados y Versionamiento

```mermaid
stateDiagram-v2
    [*] --> pending_approval : "Bot IA genera borrador (Origin=sistema)"
    [*] --> draft : "Asesor guarda borrador (Origin=asesor)"
    [*] --> sent : "Asesor crea y envia por WhatsApp (Origin=asesor)"

    pending_approval --> pending_approval : "Enriquecimiento IA in-place (<3h) o PATCH CRM"
    pending_approval --> sent : "Aprobar (CRM o /aprobar si todos UnitPrice > 0)"
    pending_approval --> rejected : "Rechazar (CRM o /rechazar)"
    pending_approval --> expired : "ValidUntil < ahora"

    draft --> draft : "Editar y Guardar cambios (PATCH)"
    draft --> sent : "Enviar por WhatsApp (nueva version v+1)"
    draft --> expired : "ValidUntil < ahora"

    sent --> superseded : "Se emite Nueva Version por WhatsApp (v+1)"
    sent --> expired : "ValidUntil < ahora"
    sent --> won : "Cierre Venta Ganada (/ganada o Pipeline)"
    sent --> lost : "Cierre Perdida (/perdida o Pipeline)"

    expired --> superseded : "Se emite Nueva Version por WhatsApp (v+1)"
    expired --> won : "Cierre con confirmacion explicita (/ganada confirmar)"
    expired --> lost : "Cierre Perdida"
```

#### Reglas de Mutabilidad y Control de Versiones
- **Editables directamente (`isEditable = true`):** Únicamente proformas en estado **`draft`** o **`pending_approval`** (además de proformas nuevas y modo `newVersionMode`). `PATCH /api/proforma` rechaza con HTTP `400` cualquier edición directa sobre proformas ya enviadas (`sent`), vencidas (`expired`) o cerradas (`won`, `lost`, `rejected`, `superseded`).
- **Inmutabilidad histórica + Nueva Versión:** Cuando una proforma está en `sent`, `expired`, `won`, `lost`, `rejected` o `superseded`, el editor se abre en **solo lectura** y habilita en cabecera el botón **`Nueva versión editable`**:
  - Activa `newVersionMode = true`, fija `parentQuoteNumber = quotation.QuoteNumber`, desbloquea todos los campos y cambia el CTA final a **`Emitir Nueva Versión por WhatsApp`**.
  - Al emitirse, `CreateQuotationRecordAsync` calcula `version = parent.Version + 1`, enlaza `ParentQuoteId = parent.Id` con `Origin = 'asesor'`, y dentro de la misma transacción marca a la proforma padre como **`superseded`**.
- **Vencimiento automático e impacto en `DealValue`:** Cada `GET /api/proforma` ejecuta `expireOverdueAndRefreshDealValues()` y recalcula `Contacts.DealValue` sumando exclusivamente proformas activas vigentes (`pending_approval` y `sent` no vencidas) en contactos que no estén cerrados (`Stage NOT IN ('won', 'lost')`).

### 3.4 Lógica de Generación Automática Ágil (IA) y Anti-Duplicado

1. **Requisitos mínimos reducidos:** El bot emite `[[PROFORMA_BORRADOR: ...]]` tan pronto el cliente identifica al menos **1 producto** (exista o no en catálogo) y manifiesta intención de cotizar/proformar o indica cantidad/datos. Los datos fiscales faltantes se marcan internamente como `POR DEFINIR` / `N/A` / `GUAYAQUIL`.
2. **Resolución de ítems:**
   - **Existe en catálogo (`GetProductByCodeAsync`):** Toma código, nombre, unidad comercial real (`Mts.` para cables/fundas por metro), marca y precio (`>= 0`). Si el producto está marcado como descontinuado y posee `SubstituteCode`, resuelve automáticamente al sustituto oficial.
   - **No existe en catálogo:** Acepta el formato `CODIGO_O_SC~Descripción limpia~Unidad=Cantidad` (o texto libre), infiere código corto si aplica (si no, `'S/C'`), normaliza la unidad (`Mts.`, `Rollo`, `Caja`, `Unid.`), infiere marca conocida si figura en el nombre (`Schneider`, `Omron`, `ABB`, `Sylvania`, etc.; si no `'Por definir'`) y asigna `UnitPrice = 0.0`.
3. **Actualización in-place sin duplicados (`< 3 horas`):** Antes de insertar una nueva fila en `Quotations`, `TryCreatePendingDraftAsync` busca si el cliente tiene una proforma abierta con `Status = 'pending_approval'`, `Origin = 'sistema'` y `CreatedAt` dentro de las últimas `3 horas`.
   - Si existe, combina los datos fiscales reales nuevos sin sobrescribir datos previos con placeholders (`POR DEFINIR`), actualiza `ItemsJson` y totales vía `UpdatePendingDraftAsync`, regenera el PDF y notifica la actualización manteniendo **una única tarjeta y un único número de proforma**.
4. **Bloqueo de seguridad ante precios pendientes (`$0.00`):**
   - Si la proforma contiene al menos un ítem con `UnitPrice <= 0.0`:
     - En el **PDF borrador**, las columnas de Precio y Subtotal imprimen **`Por definir`**.
     - El **asesor es alertado** en WhatsApp con enlace directo a `/proformas`.
     - Tanto el comando **`/aprobar`** como los botones **`Guardar, Aprobar y Enviar`** / **`Enviar Proforma por WhatsApp`** en el CRM bloquean el envío al cliente hasta que el asesor complete todos los precios unitarios mayores a `$0.00`.

### 3.5 Lógica Financiera Determinista

Para cada línea $i$:
$$\text{subtotal}_i = \text{round}(\max(0.01, q_i) \times \max(0, p_i),\ 2)$$

Totales de la proforma:
- **Subtotal bruto:** $S_{\text{bruto}} = \sum \text{subtotal}_i$
- **Descuento:** $D = \text{round}\left(S_{\text{bruto}} \times \frac{\text{clamp}(d\%, 0, 100)}{100},\ 2\right)$
  *(Nota: el input del editor CRM sugiere rango `0–50%` en pasos de `0.5%`; por comandos de WhatsApp el tope de gobernanza es `20%` para asesores y `50%` para supervisores).*
- **Base imponible:** $B = \max(0,\ S_{\text{bruto}} - D)$
- **IVA 15%:** $\text{IVA} = \text{includeIva} ? \text{round}(B \times 0.15,\ 2) : 0$ *(por defecto activo en borradores nuevos e incluso cuando el subtotal inicial es `$0.00`)*
- **Total:** $T = \text{round}(B + \text{IVA},\ 2)$

---

## 4. Contratos de API y Motor de Búsqueda

### 4.1 Endpoints del Módulo `/proformas`

| Endpoint | Método | Propósito | Reglas y salidas clave |
|---|---|---|---|
| `/api/proforma` | `GET` | Lista paginada (`9` cards/pág.) y métricas para KPIs | Ejecuta expiración automática; filtra por `origin` estricto (`sistema`/`asesor`), `status` y `search` (`QuoteNumber`, `CustomerName`, `CustomerNumber`, `ClientRuc`, `ItemsJson`); retorna `quotations`, `totalCount`, `totalPages` y `stats`. |
| `/api/proforma` | `PATCH` | Guarda ediciones de un borrador (`draft` / `pending_approval`) | Valida al menos 1 ítem; recalcula totales y `ValidUntil`; actualiza SQLite y `DealValue`; invoca `POST /api/proforma/render` (*best-effort*) para mantener el PDF en disco sincronizado. |
| `/api/proforma` | `POST` (`draft`) | Crea borrador manual desde el modal | Inserta en `Quotations` con `Status = 'draft'`, `Origin = 'asesor'`, versión incremental si hay `parentQuoteNumber`. |
| `/api/proforma` | `POST` (`pdf`) | Descarga PDF sin insertar fila nueva | Reenvía a `AgentePower /api/proforma/render` pasando `quoteNumber` si existe; retorna binario `application/pdf` con `X-Quote-Number`. |
| `/api/proforma` | `POST` (`send`) | Emite versión oficial por WhatsApp (`sent`) | Reenvía a `AgentePower /api/proforma/enviar`; registra en chat, pausa bot IA (`stage = 'negotiation'`), supera al padre (`superseded`) si aplica y devuelve `windowOpen`, `hoursSinceLastMessage` y `warning`. |
| `/api/proforma/[quoteNumber]` | `POST` | Aprueba o rechaza un borrador IA (`pending_approval`) | Reenvía a `/aprobar` o `/rechazar` en `AgentePower`; en `approve` verifica precios `> $0.00`, envía PDF por Meta API y retorna también estado de ventana 24h. |
| `/api/products` | `GET` | Buscador de catálogo eléctrico (`42,087` SKUs) | Híbrido `Code COLLATE NOCASE` + `Products_FTS` (`bm25`); filtro `priceMode = 'all' \| 'priced' \| 'unpriced'`; facetas (`brands`, `categories`, `pricedCount`, `unpricedCount`) cacheadas `10 min`. |

### 4.2 Flujos Secuenciales Principales

#### A) Flujo de Aprobación / Edición de Proforma Generada por el Sistema

```mermaid
sequenceDiagram
    actor Asesor
    participant UI as "ProformasWorkspace / Modal"
    participant API as "CRM /api/proforma"
    participant NET as "AgentePower (.NET 8)"
    participant META as "Meta WhatsApp API"

    Asesor->>UI: "Clic en card Sistema (pending_approval)"
    UI->>UI: "Muestra alerta si hay items en $0.00 ('Por cotizar') o ventana >24h"
    Asesor->>UI: "Edita cantidades / precios o anade items del catalogo"
    Asesor->>UI: "Clic en 'Guardar, Aprobar y Enviar'"
    alt "Existe algun item con unitPrice <= 0"
        UI-->>Asesor: "Bloquea envio y muestra error de precio pendiente"
    else "Todos los precios > 0"
        UI->>API: "PATCH /api/proforma (guarda items y recalcula totales)"
        API->>NET: "POST /api/proforma/render (actualiza PDF en disco)"
        UI->>API: "POST /api/proforma/{quoteNumber} (action: approve)"
        API->>NET: "POST /api/proforma/{quoteNumber}/aprobar"
        NET->>NET: "Transiciona atomica pending_approval -> sent y genera PDF final"
        NET->>META: "Upload PDF + SendDocumentAsync al cliente"
        NET-->>API: "Retorna dispatchStatus + windowOpen + warning"
        API-->>UI: "Resultado final"
        alt "windowOpen === false"
            UI-->>Asesor: "Refresca cards, mantiene modal abierto y muestra aviso para reenvio manual"
        else "windowOpen === true"
            UI-->>Asesor: "Cierra modal y refresca cards en estado Vigente"
        end
    end
```

#### B) Flujo de Búsqueda Híbrida FTS5 + B-Tree en `GET /api/products`

```mermaid
flowchart TD
    Q["Query usuario en CatalogProductSearchModal (debounce 180ms + AbortController)"] --> API["GET /api/products?search=...&priceMode=all&brand=...&page=1"]
    API --> CACHE{"¿Cache de facetas vigente (< 10 min)?"}
    CACHE -- "Si" --> F_HIT["Usa brands, categories, pricedCount, unpricedCount en RAM"]
    CACHE -- "No" --> F_MISS["Consulta DISTINCT Brand/Family + conteos y guarda TTL 10 min"]
    API --> HAS_Q{"¿Hay termino de busqueda?"}
    HAS_Q -- "No" --> BROWSE["Consulta directa indexada (idx_products_browse): Con PVP arriba -> Stock -> Nombre"]
    HAS_Q -- "Si" --> FTS_OK{"¿Existe Products_FTS?"}
    FTS_OK -- "Si" --> CTE["CTE Union: B-Tree Code COLLATE NOCASE (prioridad 0/1) + Products_FTS MATCH bm25 (prioridad 2)"]
    CTE --> ORDER["Orden: Coincidencia exacta/prefijo Codigo -> Con PVP > $0 -> bm25 -> Stock DESC"]
    FTS_OK -- "No / Fallback" --> LIKE["Fallback LIKE %search% en Name/Code/Description/Brand"]
```

---

## 5. Especificación Completa de UI/UX

### 5.1 Sistema de Diseño y Tokens Visuales

- **Tipografía:**
  - **UI / Prosa:** `Inter` (`--font-inter`, `font-sans antialiased`) con contraste alto (`text-slate-900` sobre `#FFFFFF` y `text-slate-600`/`text-slate-500` para metadatos).
  - **Datos Técnicos / Financieros:** `JetBrains Mono` (`--font-jetbrains-mono`, `font-mono`) aplicado sistemáticamente a `#QuoteNumber`, códigos SKU (`FDA-015`, `LC1D09BD`), teléfonos, CI/RUC, paginadores, cantidades y montos en USD para lectura tabular alineada.
- **Paleta Cromática y Semántica:**
  - **Superficies:** Fondo principal `#FFFFFF`, superficie de trabajo secundaria `#F7F8FA` (fondo de grilla de tarjetas, bloques de ítems resumidos, secciones del modal), bordes estructurales `#E5E7EB` / `border-slate-200`.
  - **CTA Primario de Conversión:** Azul corporativo **`bg-blue-700 hover:bg-blue-800 text-white`** (`focus-visible:ring-blue-700`), reservado exclusivamente para acciones de alto valor (`Crear Proforma`, `Listo` en buscador y alta de ítem libre) para generar saliencia visual inmediata frente a acciones secundarias (`bg-white border-slate-200`) y operativas (`bg-slate-900`).
  - **Estados y Categorías (`Badge` en `Badge.tsx`):**

| Concepto | Variante | Clases Tailwind | Uso exacto en `/proformas` |
|---|---|---|---|
| Origen `Sistema` | `ai` | `bg-purple-50 text-purple-800 border-purple-200` + icono `Bot` | Identifica proformas autogeneradas por el bot IA. |
| Origen `Asesor` | `neutral` | `bg-slate-100 text-slate-700 border-slate-200` + icono `UserCheck` | Identifica proformas creadas o versionadas manualmente. |
| `Por aprobar` (`pending_approval`) | `human` | `bg-amber-50 text-amber-800 border-amber-200` | Borrador esperando revisión/aprobación humana. |
| `Vigente` (`sent`) | `info` | `bg-blue-50 text-blue-800 border-blue-200` | Proforma enviada activa dentro de su vigencia. |
| `Aprobada` / `Venta Ganada` | `success` | `bg-emerald-50 text-emerald-800 border-emerald-200` | Proforma aprobada o negocio cerrado ganado. |
| `Rechazada` / `Vencida` / `Perdida` | `danger` | `bg-rose-50 text-rose-800 border-rose-200` | Proformas descartadas, expiradas o cerradas perdidas. |
| `Borrador` / `Reemplazada` | `neutral` | `bg-slate-100 text-slate-700 border-slate-200` | Borrador interno del asesor o versión histórica `superseded`. |
| Ítem / Precio por cotizar | Custom | `bg-amber-100 text-amber-800` | Señala ítems sin precio (`$0.00`) en tarjetas, modal y buscador. |

---

### 5.2 Anatomía UI/UX de `ProformasWorkspace` (`/proformas`)

La vista utiliza layout flex de altura completa (`flex h-full flex-col overflow-hidden bg-white`) con cabecera fija, área central scrollable (`bg-[#F7F8FA]`) y pie de paginación fijo.

1. **Cabecera Superior (Jerarquía Título + CTA Primario Único):**
   - Izquierda: Título `Proformas Comerciales` (`text-lg font-semibold`) + descripción operativa concisa.
   - Derecha: Botón primario **`Crear Proforma`** (`h-10`, `px-4`, `text-sm font-semibold`, `bg-blue-700`, `shadow-sm`, icono `FilePlus2`), separado de las métricas para cumplir la **Ley de Fitts** y priorizar la conversión.
2. **Fila de 4 KPIs Clicables (Acceso Rápido a Filtros):**
   - Grid `grid-cols-2 sm:grid-cols-4 gap-2`:
     - **`Total Proformas`** (`origin=all`, `status=all`)
     - **`Generadas por Sistema`** (`origin=sistema`, `status=all`, contador en `text-indigo-700`)
     - **`Por aprobar (IA)`** (`origin=all`, `status=pending_approval`, contador en `text-amber-700`)
     - **`Vigentes (enviadas)`** (`origin=all`, `status=sent`, contador en `text-blue-700`)
   - Resalta el KPI activo con `border-blue-600 bg-blue-50/60`, reduciendo pasos para filtrar colas urgentes (**Ley de Hick**).
3. **Barra de Filtros Combinados:**
   - **Control Segmentado de Origen:** `Todas` · `Sistema` · `Asesor` (`role="group"`).
   - **Selector de Estado:** `<select>` con las 9 opciones del ciclo de vida.
   - **Buscador Global de Proformas:** Input `type="search"` (`sm:w-80`) con debounce de `280 ms` que busca simultáneamente por `#QuoteNumber`, nombre/empresa, teléfono, CI/RUC o ítems dentro de `ItemsJson`.
4. **Grilla de Tarjetas 3×3 (`grid-cols-1 md:grid-cols-2 xl:grid-cols-3 gap-4`, 9 cards por página):**
   - Cada tarjeta es un elemento `<button>` accesible completo con hover táctil (`hover:border-slate-400 focus-visible:ring-2`) estructurado en 4 bloques por **principio Gestalt de proximidad y región común**:
     1. **Top Row:** Pill `#QuoteNumber` (`font-mono`) + Badge de Origen (`Sistema`/`Asesor`) a la izquierda; Badge de Estado a la derecha.
     2. **Bloque Cliente:** Nombre/Razón social (`truncate text-sm font-semibold`) + línea secundaria monoespaciada (`Teléfono · CI/RUC · Ciudad`).
     3. **Caja Resumen de Productos (`bg-[#F7F8FA] border-slate-100 rounded-lg p-2.5`):** Muestra hasta **3 líneas** (`• Nombre producto` truncado a la izquierda + `xCantidad Unidad` alineado a la derecha) y, si hay más, etiqueta `+N producto(s) más...`.
     4. **Footer:** Total en `font-mono text-sm font-semibold` (o **`Precio por definir`** si `TotalAmount <= 0`; si es mixto con algún ítem en `$0`, muestra además pill ámbar `Precio por definir`), fecha de vencimiento (`Vence dd mmm`) y micro-affordance `Ver / Editar →`.
5. **Estados de Interfaz:**
   - **Loading:** Grilla de `9` `Skeleton` cards respetando la geometría de la tarjeta para evitar saltos de layout.
   - **Empty State:** Contenedor con borde punteado, icono `FileText`, mensaje explicativo y CTA secundario **`+ Crear Proforma`**.
   - **Paginación Inferior:** Contador `Mostrando X de Y proforma(s)` + botones `Anterior` / páginas con elipsis inteligente (`> 7` páginas) / `Siguiente`.

---

### 5.3 Anatomía UI/UX de `ProformaEditorModal` (Modal Editor / Visor)

Modal centrado (`max-w-4xl`, `max-h-[92vh]`, `rounded-xl`, backdrop `bg-slate-900/45 backdrop-blur-[1px]`) con cierre por clic externo o tecla `Escape` (deshabilitado cuando está abierto encima `CatalogProductSearchModal`).

1. **Cabecera del Modal:**
   - Icono `FileText` + Título contextual (`Nueva Proforma Comercial` | `Proforma #...` | `Nueva versión de #...`) + Badges de Origen y Estado.
   - Si la proforma existente no es editable (`sent`, `expired`, `won`, `lost`, `rejected`, `superseded`), expone el botón **`Nueva versión editable`** con icono `RotateCw`.
2. **Zona de Banners de Feedback:**
   - **Error (`rose`):** Mensajes de validación (p. ej. ítems en `$0.00` al intentar enviar/aprobar) o advertencia crítica de envío fuera de ventana 24h.
   - **Éxito (`emerald`):** Confirmación de guardado, adición de ítems o envío.
   - **Advertencia Proactiva Ventana 24h (`amber`):** Visible automáticamente cuando `isEditable` es `true` y el último mensaje del contacto seleccionado supera las `24 horas`, orientando al asesor a descargar el PDF manualmente o solicitar al cliente que escriba primero.
3. **Sección 1 — Datos del Cliente y Condiciones (`bg-[#F7F8FA] rounded-xl p-4`):**
   - Selector de contactos WhatsApp (cuando se crea proforma nueva) para autollenar teléfono y empresa/nombre.
   - Grid responsive (`1 → 2 → 4` columnas): `Nombre / Razón social`, `Teléfono WhatsApp`, `RUC / Cédula`, `Ciudad`, `Pago`, `Entrega`, `Vigencia (días)` (`1..90`) y `Asesor comercial`.
4. **Sección 2 — Productos en Proforma:**
   - Botones de acción (en modo editable): **`+ Añadir producto del catálogo`** (abre buscador Opción C) e **`Ítem manual`** (inserta línea libre `MANUAL` en `$0.00`).
   - Cada fila en grid de 12 columnas (`md:grid-cols-12`) permite editar inline:
     - `Nombre del producto` (5 cols)
     - `Código` monoespaciado (2 cols)
     - `Cantidad (Unidad)` con stepper `-` / input numérico (`min 0.01`) / `+` (2 cols)
     - `P. Unit. USD` con indicador ámbar **`Por cotizar`** cuando `unitPrice <= 0` (2 cols)
     - Subtotal calculado al instante + botón `Trash2` eliminar (1 col).
5. **Sección 3 — Totales y Descuento:**
   - Controles a la izquierda: `Descuento %` (`0–50`, paso `0.5`) y checkbox `Incluir IVA 15%`.
   - Desglose alineado a la derecha: Subtotal, Descuento (en `text-rose-700` si `> 0`), IVA 15% y Total destacado.
6. **Barra de Acciones (Footer Sticky):**
   - **Izquierda (utilidades y descarte):** `PDF` (descarga inmediata sin duplicar registro vía `/api/proforma/render`), `Copiar` (genera resumen formateado para pegar en WhatsApp con `*negritas*` y confirmación temporal `Copiado`) y `Rechazar` (solo si `status === 'pending_approval'`).
   - **Derecha (progresión y cierre):**
     - En borrador existente (`draft` o `pending_approval`): `Guardar cambios`.
     - En proforma nueva: `Guardar borrador` (`draft` local `Asesor`).
     - Acción principal de envío: `Guardar, Aprobar y Enviar` (para `pending_approval`), `Emitir Nueva Versión por WhatsApp` (en `newVersionMode`) o `Enviar Proforma por WhatsApp`.

---

### 5.4 Anatomía UI/UX de `CatalogProductSearchModal` (Buscador Opción C)

Diseñado bajo la estrategia **Opción C** para evitar que el `64.7%` del catálogo sin PVP cargado (`27,246` de `42,087` SKUs) quede oculto al equipo comercial:

1. **Barra de Búsqueda y Filtros:**
   - Input principal con `autoFocus`, debounce de **`180 ms`** y cancelación automática de solicitudes previas con **`AbortController`** (evita *race conditions* al teclear rápido).
   - Selector de marcas con conteo total (`Todas las marcas (N)`).
   - Segmented control de precio iniciado en **`Todos`**: `Todos` · `Con PVP (14,841)` · `Sin PVP (27,246)`.
2. **Lista de Resultados (`MODAL_PAGE_SIZE = 12`, `max-h-[46vh]` scrollable):**
   - **Producto con PVP (`Price > 0`):** Fondo blanco, badge `PVP` esmeralda, precio formateado USD + unidad, botón oscuro `Añadir`.
   - **Producto sin PVP (`Price <= 0`):** Borde y tinte ámbar suave (`border-amber-200 bg-amber-50/35`), badge **`Precio por cotizar`**, etiqueta `Por definir` y botón **`Añadir (sin PVP)`**.
   - **Producto Descontinuado:** Badge rojo `Descontinuado` mostrando `Sust: {SubstituteCode}` si existe sustituto oficial.
3. **Flujo de Multiselección en Lote + Vía de Escape:**
   - Al añadir un producto, **el modal permanece abierto**, el botón cambia a estado confirmado verde **`✓ Añadido (xN)`** y el botón de cierre del footer actualiza el contador **`Listo (N añadidos)`**.
   - Si no hay resultados para la búsqueda escrita, el estado vacío ofrece el botón directo **`+ Añadir "{texto buscado}" como ítem libre ($0.00)`** para incorporarlo con código `S/C` sin perder fluidez.

---

### 5.5 Usabilidad, Accesibilidad y Diseño Responsivo

- **Responsive Design:**
  - Grilla principal: `1` columna (móvil `< 768px`) → `2` columnas (`md >= 768px`) → `3` columnas (`xl >= 1280px`).
  - KPIs clicables: `2x2` en móvil → `4` columnas en `sm >= 640px`.
  - Editor modal: filas de formulario de `1 → 2 → 4` columnas y filas de productos apiladas en móvil vs `12` columnas horizontales en `md+`.
- **Accesibilidad (WCAG):**
  - Diálogos semánticos con `role="dialog"`, `aria-modal="true"`, `aria-labelledby` y `aria-describedby`.
  - Grupos de botones segmentados con `role="group"` y `aria-label` descriptivos en todos los inputs y botones iconográficos (`Cerrar proforma`, `Eliminar ítem`, `Cerrar modal`).
  - Indicadores visibles de foco por teclado (`focus-visible:ring-2`) y jerarquía de tamaños táctiles de `h-9` (`36px`) a `h-10` (`40px`) en acciones principales.

---

## 6. Matriz de Validaciones, Edge Cases y Comportamiento del Sistema

| Escenario / Edge Case | Comportamiento exacto implementado |
|---|---|
| **Asesor intenta aprobar o enviar proforma con algún ítem en `$0.00`** | Bloqueado tanto en UI (`ProformaEditorModal`: mensaje de error inline) como en backend (`ApproveAndSendAsync`: error `400` con enlace a `/proformas`). Sí permite **`Guardar cambios`** y **`PDF`**. |
| **Asesor pulsa el botón `PDF` varias veces mientras edita** | Invoca `POST /api/proforma/render`, descarga el PDF actualizado al instante con el mismo `QuoteNumber` y **no crea filas duplicadas** en SQLite. |
| **Cliente completa nombre, cédula/RUC o ciudad en un turno posterior de WhatsApp** | Si existe un borrador abierto (`pending_approval`, `Origin = 'sistema'`) de menos de 3 horas, `UpdatePendingDraftAsync` lo enriquece *in-place* preservando el mismo `#QuoteNumber`. |
| **Cliente pide producto no existente en catálogo por WhatsApp o en el buscador** | La IA lo crea con código/modelo o `S/C`, unidad/marca inferidas y `unitPrice = 0` (`Precio por definir`). En el CRM, el buscador permite **Opción C** + botón de escape para ítem libre `$0.00`. |
| **Envío por WhatsApp a un cliente con ventana de 24h cerrada (`>= 24h`)** | El modal muestra banner preventivo antes de enviar; tras emitir, `AgentePower` guarda la versión en CRM (`sent`), advierte `windowOpen = false` y mantiene el modal abierto para que el asesor descargue el PDF y lo envíe manualmente. |
| **Proforma abierta con más de `ValidityDays` (7 días por defecto) vencidos** | `expireOverdueAndRefreshDealValues()` la transiciona a `expired`, excluye su monto de `Contacts.DealValue`, bloquea edición directa y habilita **`Nueva versión editable`**. |
