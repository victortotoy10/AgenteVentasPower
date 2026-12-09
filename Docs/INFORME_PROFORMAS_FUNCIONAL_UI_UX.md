# Informe Técnico, Funcional y de Diseño UI/UX: Módulo de Gestión de Proformas (`/proformas`)

**Sistema:** Power ElectriMK CRM (`Next.js 16.4.6` + `React 19` + `Tailwind CSS v4` + `SQLite WAL`) integrado con `AgentePower` (`.NET 8` + `QuestPDF` + `Google Gemini` + `Meta WhatsApp Cloud API`)  
**Fecha de actualización:** 2026-12-08  
**Rutas principales:** `/proformas`, `/proformas/nueva`, `/proformas/[quoteNumber]` (con redirección permanente `/catalog` -> `/proformas`)

---

## 1. Resumen Ejecutivo y Propósito del Módulo

El módulo **`/proformas`** reemplaza la antigua página estática de catálogo (`/catalog`) y centraliza todo el ciclo comercial de cotización de **Power ElectriMK S.A.S.** Su interfaz evolucionó desde el primer modal editor hacia una **arquitectura multipágina SSR + vista agrupada por cliente + drawer de historial de versiones**, ofreciendo mayor amplitud visual para tablas multi-ítem, trazabilidad entre versiones y continuidad directa desde `/proformas` y desde la Bandeja WhatsApp (`/`).

Su propósito unifica en un solo flujo los dos orígenes de proformas del negocio:
1. **Proformas generadas por el Sistema (`Origin = 'sistema'`):** Borradores creados en tiempo real por el Agente IA (`GeminiAiAgentService` + `QuotationApprovalService`) desde conversaciones de WhatsApp, tanto con productos del catálogo (`42,087` SKUs) como con ítems fuera de catálogo o pendientes de precio (`$0.00`).
2. **Proformas creadas o versionadas manualmente por el Asesor (`Origin = 'asesor'`):** Cotizaciones nuevas desde `/proformas/nueva`, borradores manuales guardados antes de emitir y nuevas versiones editables (`/proformas/nueva?from=...`) generadas a partir de proformas previas enviadas, vencidas o cerradas.

### Inventario Real de Archivos del Módulo (`4,438+` líneas)

| Capa | Archivo | Líneas | Responsabilidad principal |
|---|---|---|---|
| **Lista App Router** | `CRM/src/app/proformas/page.tsx` | `5` | Punto de entrada `/proformas` (renderiza `ProformasWorkspace`). |
| **Alta / Versión SSR** | `CRM/src/app/proformas/nueva/page.tsx` | `47` | Server Component dinámico (`?from=` carga proforma padre en modo `new_version`, contactos recientes y ventana 24h). |
| **Detalle / Edición SSR** | `CRM/src/app/proformas/[quoteNumber]/page.tsx` | `60` | Server Component dinámico que resuelve `QuoteNumber` o `Id`, padre, ventana 24h y pantalla 404 controlada si no existe. |
| **Redirección Legado** | `CRM/src/app/catalog/page.tsx` | `5` | Redirige `redirect('/proformas')` preservando enlaces antiguos. |
| **Workspace Agrupado UI** | `CRM/src/components/proformas/ProformasWorkspace.tsx` | `669` | Cabecera, CTA `Crear Proforma`, 4 KPIs clicables, filtros combinados, grilla 3×3 agrupada por cliente (`PAGE_SIZE = 9`) y paginación. |
| **Editor Dedicado UI** | `CRM/src/components/proformas/ProformaEditorPage.tsx` | `1,667` | Vista completa 12 cols (`8+4` sticky) para creación, edición, rechazo, descarga PDF, copia WhatsApp y emisión/aprobación. |
| **Drawer Historial UI** | `CRM/src/components/proformas/ClientQuotationsDrawer.tsx` | `628` | Panel lateral con todas las versiones del cliente (`Activas` / `Históricas`), línea temporal, ventana 24h y acciones rápidas. |
| **Buscador Opción C UI** | `CRM/src/components/proformas/CatalogProductSearchModal.tsx` | `438` | Buscador FTS5 sobre los `42,087` SKUs (`14,841` con PVP y `27,246` sin PVP), multiselección e ítem libre `$0.00`. |
| **Helpers UI Proformas** | `CRM/src/lib/proforma-ui.ts` | `183` | `STATUS_BADGE_MAP`, `parseProformaItems`, `countUnpricedItems`, `downloadProformaPdf`, `buildWhatsAppQuoteSummary`, `formatClientMetaLine`. |
| **Helpers SSR Proformas** | `CRM/src/lib/proforma-server.ts` | `151` | Consultas servidor (`getQuotationByNumberOrId`, `getParentQuoteSummary`, `getCustomerWindow24h`, `getRecentContactsForEditor`). |
| **Estados de Producto** | `CRM/src/lib/product-status.ts` | `111` | `isDiscontinuedProductStatus` consumido en `CatalogProductSearchModal` (fuente única de verdad). |
| **API Proformas CRM** | `CRM/src/app/api/proforma/route.ts` | `820` | `GET` agrupado por cliente / por `customerNumber`, `PATCH` de borradores + `/render`, `POST` (`draft`, `pdf`, `send`). |
| **API Aprobación CRM** | `CRM/src/app/api/proforma/[quoteNumber]/route.ts` | `99` | Proxy RBAC (`advisor`, `sales_manager`) para aprobar (`/aprobar`) o rechazar (`/rechazar`) en `AgentePower`. |
| **Motor .NET 8** | `AgentePower/Services/QuotationApprovalService.cs` · `ProformaPdfService.cs` · `Program.cs` | — | Parsing IA, anti-duplicado in-place, cálculo financiero determinista, PDF A4 (`QuestPDF`) y envío Meta API. |

---

## 2. Arquitectura General, Rutas SSR, RBAC y Flujo End-to-End

El CRM (`Next.js`) y el motor conversacional (`AgentePower`) operan como servicios independientes sobre una base **SQLite en modo `WAL`** (`agente_ventas.db`, `busy_timeout = 5000 ms`) y se comunican por HTTP interno (`127.0.0.1:5252`) autenticado con `X-Api-Key`.

```mermaid
flowchart LR
    WA["Cliente WhatsApp"] <--> META["Meta Cloud API"]
    META <--> AG["AgentePower (.NET 8 :5252)"]
    AG --> QAS["QuotationApprovalService + ProformaPdfService"]
    QAS <--> DB[("SQLite Compartido agente_ventas.db (WAL)")]
    SSR["Next.js SSR (/proformas/nueva y /[quoteNumber]) + proforma-server.ts"] <--> DB
    WS["ProformasWorkspace (/proformas) + ClientQuotationsDrawer"] <--> DB
    ED["ProformaEditorPage (8+4 cols)"] -- "POST render / enviar / aprobar / rechazar" --> AG
```

### Principios Arquitectónicos Clave

1. **Aislamiento RBAC estricto:** Tanto `GET/PATCH/POST /api/proforma` como `POST /api/proforma/[quoteNumber]` exigen `requireRoleSession(request, ['advisor', 'sales_manager'])`; el rol `admin` queda aislado con **HTTP `403`** en todos los flujos comerciales.
2. **Carga inicial SSR en el editor (`force-dynamic`):** `/proformas/nueva` y `/proformas/[quoteNumber]` resuelven la cotización, el padre, la ventana Meta 24h y los contactos recientes directamente en servidor (`src/lib/proforma-server.ts`) antes de hidratar `ProformaEditorPage`, evitando pantallas de carga intermedias.
3. **Separación de cálculo y generación documental:** El frontend recalcula totales en vivo para feedback instantáneo, pero **todo cálculo oficial persistido al emitir o generar PDF se ejecuta de forma determinista en C#** (`ProformaPdfService.CalculateTotals`).
4. **Renderizado sin efectos secundarios (`/api/proforma/render`):** Pulsar `PDF` o guardar un borrador (`PATCH`) regenera el binario/archivo PDF sin crear filas duplicadas en `Quotations`.
5. **Resiliencia ante ventana WhatsApp de 24h cerrada:** `AgentePower` evalúa la antigüedad del último mensaje entrante del cliente; si supera `24 horas` (`windowOpen === false`), `ProformaEditorPage` advierte proactivamente antes de enviar y muestra `postEmitBanner` tras emitir con acceso directo a **`Descargar PDF`** y **`Copiar texto WA`**.

---

## 3. Modelo de Datos, Agrupación por Cliente y Lógica de Negocio

### 3.1 Estructura de `Quotations` e `ItemsJson`

| Columna | Tipo | Descripción funcional |
|---|---|---|
| `Id` | `INTEGER PK` | Identificador autoincremental. |
| `QuoteNumber` | `TEXT` | Número correlativo `YYYYMM000001` (año+mes Ecuador `UTC-5` + secuencia 6 dígitos). |
| `CustomerNumber` | `TEXT` | Teléfono WhatsApp normalizado (`593...`) o `'N/A'` en borradores locales sin contacto. |
| `CustomerName` | `TEXT` | Nombre o razón social del cliente. |
| `Status` | `TEXT` | `draft`, `pending_approval`, `sent`, `approved`, `rejected`, `expired`, `superseded`, `won`, `lost`. |
| `Origin` | `TEXT` | Categoría estricta de origen: **`'sistema'`** o **`'asesor'`**. |
| `Version` | `INTEGER` | Versión correlativa (`1`, `2`, `3`...). |
| `ParentQuoteId` | `INTEGER` | FK lógica al `Id` de la proforma padre cuando se emite una nueva versión. |
| `ItemsJson` | `TEXT (JSON)` | Arreglo de líneas (`productId`, `code`, `name`, `brand`, `unit`, `unitPrice`, `quantity`, `subtotal`). |
| `Subtotal` / `Discount` / `IvaAmount` / `TotalAmount` | `REAL` | Totales en USD (IVA por defecto `15%`). |
| `ClientRuc` / `ClientCity` / `ClientAddress` | `TEXT` | Datos fiscales (`'N/A'` / `'GUAYAQUIL'` si aún pendientes). |
| `PaymentTerms` / `DeliveryNote` / `AdvisorName` | `TEXT` | Condiciones comerciales y firma PDF. |
| `ValidityDays` / `ValidUntil` | `INTEGER / DATETIME` | Vigencia (`1..90` días, `7` por defecto) y fecha límite UTC. |
| `PdfPath` / `ClosedAt` / `LostReason` | `TEXT / DATETIME` | Ruta relativa del PDF (`proformas/Cotizacion_{QuoteNumber}.pdf`), cierre y motivo de pérdida. |

### 3.2 Regla de Agrupación por Cliente (`ClientQuotationGroup`)

Para evitar que clientes con múltiples borradores o versiones saturen la grilla principal, `GET /api/proforma` agrupa por defecto las proformas por `CustomerNumber` (en orden de relevancia/actividad):
- Cada tarjeta representa **`1 cliente`** (`ClientQuotationGroup`), exponiendo su **`primaryQuote`** (la versión prioritaria activa), `versionsCount` y el resumen de versiones secundarias (`+1 borrador`, `+1 vigente`, etc.).
- Cuando `GET /api/proforma` recibe `customerNumber=...`, devuelve el listado plano de todas las versiones de ese cliente para alimentar **`ClientQuotationsDrawer`**.

### 3.3 Regla Estricta `Sistema` vs. `Asesor` y Máquina de Estados

- **`Sistema` (`Origin = 'sistema'`):** Proformas creadas automáticamente por el Bot IA desde WhatsApp. Aunque el asesor las edite o complete precios en `$0.00` y las apruebe, **conservan su origen `Sistema`**.
- **`Asesor` (`Origin = 'asesor'`):** Proformas creadas manualmente en `/proformas/nueva` o versionadas con **`Nueva versión editable`** (`/proformas/nueva?from=...`), incluso si la proforma padre fue generada originalmente por `Sistema`.

```mermaid
stateDiagram-v2
    [*] --> pending_approval : "Bot IA genera borrador (Origin=sistema)"
    [*] --> draft : "Asesor guarda borrador (Origin=asesor)"
    [*] --> sent : "Asesor emite directo por WhatsApp (Origin=asesor)"

    pending_approval --> pending_approval : "Enriquecimiento IA in-place (<3h) o PATCH CRM"
    pending_approval --> sent : "Guardar, Aprobar y Enviar (todos UnitPrice > 0)"
    pending_approval --> rejected : "Rechazar proforma (menu Mas acciones)"
    pending_approval --> expired : "ValidUntil < ahora"

    draft --> draft : "Guardar cambios (PATCH)"
    draft --> sent : "Enviar Proforma por WhatsApp"
    draft --> expired : "ValidUntil < ahora"

    sent --> superseded : "Nueva version emitida (v+1)"
    sent --> expired : "ValidUntil < ahora"
    sent --> won : "Cierre Venta Ganada (/ganada o Inspector)"
    sent --> lost : "Cierre Perdida (/perdida o Inspector)"

    expired --> superseded : "Nueva version emitida (v+1)"
    expired --> won : "Cierre con confirmacion"
    expired --> lost : "Cierre Perdida"
```

#### Mutabilidad, Vencimiento e Impacto en `DealValue`
- **Editables directamente (`isEditable`):** Solo `draft`, `pending_approval`, modo `create` y `new_version`. Proformas `sent`, `expired`, `won`, `lost`, `rejected` o `superseded` se abren en **solo lectura** en `/proformas/[quoteNumber]` con CTA primario **`Nueva versión editable`**.
- **Vencimiento automático:** Cada consulta `GET /api/proforma` ejecuta `expireOverdueAndRefreshDealValues()`, transicionando proformas vencidas a `expired` y recalculando `Contacts.DealValue` sumando proformas activas vigentes en contactos abiertos.

### 3.4 Lógica Financiera Determinista e Anti-Duplicado IA

- **Cálculo de líneas:** $\text{subtotal}_i = \text{round}(\max(0.01, q_i) \times \max(0, p_i),\ 2)$, con $S_{\text{bruto}} = \sum \text{subtotal}_i$.
- **Descuento e IVA:** $D = \text{round}(S_{\text{bruto}} \times \frac{\text{clamp}(d\%, 0, 100)}{100},\ 2)$, base $B = \max(0, S_{\text{bruto}} - D)$, $\text{IVA} = \text{includeIva} ? \text{round}(B \times 0.15,\ 2) : 0$, $T = \text{round}(B + \text{IVA},\ 2)$.
- **Enriquecimiento in-place (`< 3h`):** Si el cliente tiene una proforma abierta `pending_approval` + `Origin = 'sistema'` creada hace menos de `3 horas`, `AgentePower` la actualiza *in-place* sin sobrescribir datos fiscales válidos ni duplicar tarjetas.
- **Bloqueo `$0.00`:** Cualquier línea con `UnitPrice <= 0` imprime `Por definir` en PDF borrador y **bloquea** el envío/aprobación por WhatsApp tanto en UI como en `.NET 8`.

---

## 4. Contratos de API y Flujos Secuenciales

### 4.1 Endpoints del Módulo `/proformas`

| Endpoint | Método | Propósito | Reglas y salidas clave |
|---|---|---|---|
| `/api/proforma` | `GET` | Grilla agrupada por cliente o historial individual | Ejecuta expiración automática; sin `customerNumber` devuelve `groups` (`ClientQuotationGroup[]`), `stats` (`total`, `clientsCount`, `sistemaCount`, `pendingCount`, `sentCount`, `wonCount`) y paginación (`PAGE_SIZE = 9`); con `customerNumber` devuelve todas las versiones de ese cliente + `windowOpen`. |
| `/api/proforma` | `PATCH` | Guarda cambios de un borrador editable | Valida al menos 1 ítem; recalcula totales y `ValidUntil`; actualiza `DealValue` e invoca `/api/proforma/render` (*best-effort*) para mantener el PDF sincronizado. |
| `/api/proforma` | `POST` (`draft`) | Crea borrador manual | Inserta con `Status = 'draft'`, `Origin = 'asesor'`, versión incremental si hay `parentQuoteNumber`. |
| `/api/proforma` | `POST` (`pdf`) | Genera y descarga PDF sin duplicar fila | Proxy a `/api/proforma/render` enviando `quoteNumber` si existe; retorna `application/pdf` con cabecera `X-Quote-Number`. |
| `/api/proforma` | `POST` (`send`) | Emite versión oficial por WhatsApp | Proxy a `/api/proforma/enviar`; marca al padre `superseded` si aplica, pausa bot IA (`stage = 'negotiation'`) y retorna `windowOpen`, `hoursSinceLastMessage` y `warning`. |
| `/api/proforma/[quoteNumber]` | `POST` | Aprueba o rechaza borrador IA (`pending_approval`) | Proxy RBAC hacia `/aprobar` o `/rechazar` en `AgentePower`; valida precios `> $0.00` al aprobar y retorna `windowOpen` + `warning`. |
| `/api/products` | `GET` | Buscador catálogo eléctrico (`42,087` SKUs) | Híbrido `Code COLLATE NOCASE` + `Products_FTS` (`bm25`); soporta `priceMode`, `brand`, `category`, `status`; facetas cacheadas `10 min`. |

### 4.2 Flujos Secuenciales Principales

#### A) Flujo de Edición, Aprobación y Recuperación ante Ventana 24h (`ProformaEditorPage`)

```mermaid
sequenceDiagram
    actor Asesor
    participant Card as "ProformasWorkspace (/proformas)"
    participant Ed as "ProformaEditorPage (/proformas/[quoteNumber])"
    participant API as "CRM /api/proforma"
    participant NET as "AgentePower (.NET 8)"

    Asesor->>Card: "Clic en Cotizar / Revisar / Editar"
    Card->>Ed: "Navega a /proformas/[quoteNumber] (SSR precargado)"
    opt "Faltan precios ($0.00) o hay ventana 24h cerrada"
        Ed-->>Asesor: "Muestra bloqueo explicito de envio y/o banner de ventana 24h"
    end
    Asesor->>Ed: "Añade productos (CatalogProductSearchModal) y edita cantidades/precios"
    Asesor->>Ed: "Pulsa Guardar, Aprobar y Enviar"
    Ed->>API: "PATCH /api/proforma + POST /api/proforma/[quoteNumber] (approve)"
    API->>NET: "POST /aprobar -> PDF QuestPDF + Meta SendDocumentAsync"
    NET-->>Ed: "Retorna windowOpen + warning"
    alt "windowOpen === false"
        Ed-->>Asesor: "Muestra postEmitBanner con Descargar PDF y Copiar texto WA"
    else "windowOpen === true"
        Ed-->>Asesor: "Banner exito y estado Vigente (solo lectura)"
    end
```

#### B) Historial por Cliente (`ClientQuotationsDrawer`) y Nueva Versión

```mermaid
sequenceDiagram
    actor Asesor
    participant Grid as "ProformasWorkspace"
    participant Drawer as "ClientQuotationsDrawer"
    participant API as "GET /api/proforma?customerNumber=..."
    participant NewPage as "/proformas/nueva?from=..."

    Asesor->>Grid: "Clic en pill N versiones de la tarjeta cliente"
    Grid->>Drawer: "Abre drawer lateral con versions del grupo"
    Drawer->>API: "Carga hasta 50 versiones + windowOpen actualizado"
    Asesor->>Drawer: "Filtra Todas / Activas / Historicas o pulsa Copiar WA / PDF"
    Asesor->>Drawer: "Pulsa Nueva version o Nueva version editable desde vN"
    Drawer->>NewPage: "Navega a /proformas/nueva?from=QuoteNumber (mode = new_version)"
```

#### C) Búsqueda Híbrida FTS5 + B-Tree en `CatalogProductSearchModal`

```mermaid
flowchart TD
    Q["Query usuario en CatalogProductSearchModal (debounce 180ms + AbortController)"] --> API["GET /api/products?search=...&priceMode=all&brand=...&page=1"]
    API --> CACHE{"¿Cache de facetas vigente (< 10 min)?"}
    CACHE -- "Si" --> F_HIT["Usa brands, categories, pricedCount, unpricedCount en RAM"]
    CACHE -- "No" --> F_MISS["Consulta DISTINCT Brand/Family + conteos y guarda TTL 10 min"]
    API --> HAS_Q{"¿Hay termino de busqueda?"}
    HAS_Q -- "No" --> BROWSE["Consulta directa indexada (idx_products_browse): Con PVP -> Stock -> Nombre"]
    HAS_Q -- "Si" --> FTS_OK{"¿Existe Products_FTS?"}
    FTS_OK -- "Si" --> CTE["CTE Union: Code COLLATE NOCASE (prioridad 0/1) + Products_FTS MATCH bm25 (prioridad 2)"]
    CTE --> ORDER["Orden: Coincidencia exacta/prefijo Codigo -> Con PVP > $0 -> bm25 -> Stock DESC"]
    FTS_OK -- "No / Fallback" --> LIKE["Fallback LIKE %search% en Name/Code/Description/Brand"]
```

---

## 5. Especificación Completa de UI/UX por Vista y Componente

### 5.1 Design System y Tokens Visuales (`src/lib/proforma-ui.ts`)

- **Tipografía:** `Inter` (`font-sans antialiased`) para interfaz y `JetBrains Mono` (`font-mono tabular-nums`) obligatorio en `#QuoteNumber`, versión (`v1`), códigos SKU, teléfonos, RUC/Cédula, fechas, paginadores, cantidades y montos en USD.
- **Paleta de superficies y CTAs:**
  - Fondo principal `#FFFFFF`, superficie de contraste `#F7F8FA`, bordes `border-slate-200`.
  - **CTA Primario único:** **`bg-blue-700 hover:bg-blue-800 text-white`** (`#1D4ED8`) en `Crear Proforma`, acciones urgentes de tarjeta (`Cotizar`, `Revisar`), `Enviar Proforma por WhatsApp` / `Guardar, Aprobar y Enviar`, `Nueva versión editable` y `Listo` en buscador.
- **Tabla completa de `STATUS_BADGE_MAP`:**

| Estado (`QuotationStatus`) | Etiqueta UI | Variante `Badge` | Clases Tailwind |
|---|---|---|---|
| `draft` | `Borrador` | `neutral` | `bg-slate-100 text-slate-700 border-slate-200` |
| `pending_approval` | `Por aprobar` | `human` | `bg-amber-50 text-amber-800 border-amber-200` |
| `sent` | `Vigente` | `info` | `bg-blue-50 text-blue-800 border-blue-200` |
| `approved` | `Aprobada` | `success` | `bg-emerald-50 text-emerald-800 border-emerald-200` |
| `won` | `Venta Ganada` | `success` | `bg-emerald-50 text-emerald-800 border-emerald-200` |
| `rejected` | `Rechazada` | `danger` | `bg-rose-50 text-rose-800 border-rose-200` |
| `expired` | `Vencida` | `danger` | `bg-rose-50 text-rose-800 border-rose-200` |
| `lost` | `Perdida` | `danger` | `bg-rose-50 text-rose-800 border-rose-200` |
| `superseded` | `Reemplazada` | `neutral` | `bg-slate-100 text-slate-700 border-slate-200` |

---

### 5.2 Anatomía UI/UX de `ProformasWorkspace` (`/proformas`)

1. **Cabecera Superior + CTA Primario:** Título `Proformas Comerciales` con descripción de vista agrupada por cliente + enlace botón **`Crear Proforma`** (`href="/proformas/nueva"`, `h-10 bg-blue-700`).
2. **4 KPIs Clicables (`grid-cols-2 sm:grid-cols-4 gap-2`):**
   - **`Total Proformas`** (`origin=all`, `status=all`)
   - **`Sistema`** (`origin=sistema`, `status=all`, contador `text-purple-800`)
   - **`Por aprobar`** (`origin=all`, `status=pending_approval`, contador `text-amber-700`)
   - **`Vigentes`** (`origin=all`, `status=sent`, contador `text-blue-700`)
3. **Barra Unificada de Filtros:**
   - Control segmentado de origen (`Todas` · `Sistema` · `Asesor`), `<select aria-label="Filtrar por estado">` (con `Todos los estados` + 8 estados) y buscador global (`sm:w-80`) con debounce `280ms`.
4. **Grilla 3×3 de Tarjetas Agrupadas por Cliente (`PAGE_SIZE = 9`, `1 -> 2 -> 3` cols):**
   - Cada `<article>` representa **1 cliente** y mantiene altura uniforme en **4 filas**:
     1. **Fila 1 — Cliente e Historial:** Nombre/Razón social a la izquierda + indicador de versiones a la derecha (si `versionsCount > 1`, botón interactivo en `text-blue-700` con icono `History` que abre `ClientQuotationsDrawer`; si `1 versión`, etiqueta sutil). Debajo, línea monoespaciada `formatClientMetaLine` (`Teléfono · RUC · Ciudad`).
     2. **Fila 2 — Proforma Prioritaria + Badges:** `#QuoteNumber · v{Version}` en `font-mono` a la izquierda; `Badge` de origen (`Sistema` / `Asesor`) y `Badge` de estado a la derecha.
     3. **Fila 3 — Caja Resumen (`bg-[#F7F8FA] min-h-[76px]`):** Muestra hasta **2 ítems** (`slice(0, 2)`) con badge `Por cotizar` si `unitPrice <= 0` y cantidad/unidad en `font-mono`, más indicador `+{extraCount} más...`. En la línea inferior muestra vigencia (`Sin emitir` o `Vence dd mmm`) a la izquierda y alerta `N ítem(s) en $0.00` (o resumen secundario `+N borrador(es)` / `+N vigente(s)`) a la derecha.
     4. **Fila 4 — Footer Uniforme:** Total USD en `font-mono` (o **`Precio por definir`**) a la izquierda y siempre **2 acciones** a la derecha: botón **`PDF`** + enlace contextual:
        - `pending_approval` con `$0.00` -> **`Cotizar`** (`bg-blue-700`, icono `Tag`)
        - `pending_approval` con precios completos -> **`Revisar`** (`bg-blue-700`, icono `CheckCircle2`)
        - `draft` -> **`Editar`** (borde neutro, icono `Pencil`)
        - Resto de estados -> **`Ver`** (borde neutro, icono `Eye`)
5. **Estados y Paginación:** `9` `Skeleton` cards en carga, estado vacío con CTA `Crear Proforma` y paginador inferior con elipsis inteligente (`> 7` páginas).

---

### 5.3 Anatomía UI/UX de `ClientQuotationsDrawer` (Historial de Versiones)

Panel deslizante derecho (`role="dialog"`, `aria-labelledby="client-drawer-title"`, cierre con `Escape` o clic fuera) que consulta hasta `50` versiones del cliente vía `/api/proforma?customerNumber=...`:
- **Cabecera:** Nombre/teléfono del cliente, metadatos fiscales (`formatClientMetaLine`), aviso de ventana Meta 24h abierta o cerrada y filtro segmentado (`Todas` / `Activas` / `Históricas`).
- **Cuerpo Temporal:** Separa visualmente las **versiones activas** (`pending_approval`, `draft`, `sent`) de las **versiones históricas** (`won`, `lost`, `rejected`, `expired`, `superseded`), usando puntos de línea temporal codificados por color (`getTimelineDotClass`). Cada fila ofrece acceso a **`Copiar WA`**, **`Nueva versión`**, **`PDF`** y **`Ver` / `Editar`**.
- **Footer fijo:** Botón **`Nueva versión editable desde v{latestVersionNum}`** apuntando a `/proformas/nueva?from=...`.

---

### 5.4 Anatomía UI/UX de `ProformaEditorPage` (`/proformas/nueva` y `/proformas/[quoteNumber]`)

Página de pantalla completa (`flex h-full flex-col bg-[#F7F8FA]`) con **cabecera sticky**, banners contextuales y layout de **12 columnas (`max-w-[1440px]`, `lg:grid-cols-12`)**:

1. **Cabecera Sticky:**
   - Izquierda: Enlace **`Volver a Proformas`** (`ArrowLeft`), título `#QuoteNumber` / `Nueva Proforma Comercial` / `Nueva versión de #...`, versión padre si existe y `Badge` de Origen + Estado.
   - Derecha:
     - Menú secundario `MoreVertical` (`Más acciones`) en borradores `pending_approval` con confirmación inline en dos pasos para **`Rechazar proforma`**.
     - Botones utilitarios **`Copiar WA`** (retroalimentación temporal `Copiado`) y **`PDF`** (descarga inmediata sin insertar filas).
     - En proformas de solo lectura (`sent`, `expired`, `won`, `lost`, `rejected`, `superseded`): botón **`Nueva versión editable`** (`bg-blue-700`, icono `RotateCw`).
2. **Banners de Contexto y Errores:**
   - **`postEmitBanner` (ámbar tras emitir con ventana 24h cerrada):** Permite **`Descargar PDF`** y **`Copiar texto WA`** inmediatamente sin abandonar la vista.
   - **Advertencia proactiva ventana 24h cerrada:** Visible cuando `windowInfo.windowOpen === false`, y actualizada dinámicamente al seleccionar otro cliente en el editor.
   - Banners de error (`rose`) y éxito (`emerald`).
3. **Columna Izquierda (`lg:col-span-8`, flujo principal):**
   - **Sección 1 — Identidad del cliente:** Con colapso inteligente (`shouldStartClientExpanded`): si el contacto ya tiene nombre, teléfono, RUC y ciudad completos al abrir, se muestra resumido con botón **`Editar cliente`**; si faltan datos (`N/A` / `POR DEFINIR`) o se está creando una proforma, se despliega con selector de contactos WhatsApp, campos fiscales y botón **`Listo`** al completar.
   - **Sección 2 — Productos en proforma:** Cabecera con contador de ítems, aviso *"Precios unitarios netos (sin IVA)"* y acciones **`Añadir del catálogo`** (abre `CatalogProductSearchModal`) e **`Ítem manual`** (`MANUAL` en `$0.00`). Tabla editable (`overflow-x-auto`) con nombre, SKU `font-mono`, stepper `-`/`input`/`+` de cantidad (`min 0.01`), `P. Unit. USD` con aviso `$0.00`, subtotal en vivo y botón eliminar (`Trash2`).
   - **Sección 3 — Condiciones comerciales (`xl:grid-cols-4`):** `Pago`, `Entrega`, `Vigencia (días)` y `Asesor` (limpia el sufijo `(Borrador IA)` automáticamente mediante `stripBotAdvisorSuffix`).
4. **Columna Derecha Sticky (`lg:sticky lg:top-6 lg:col-span-4`, Resumen Financiero):**
   - Desglose en vivo: Subtotal, input `Descuento %` (`0–50`, paso `0.5`), checkbox `IVA 15%`, y **`Total proforma`** destacado en **`font-mono text-2xl font-bold tabular-nums`**.
   - **Bloque de candado explícito:** Si `isEditable && unpricedCount > 0`, muestra caja ámbar con icono `Lock` indicando exactamente cuántos ítems faltan cotizar en `$0.00` y deshabilita el botón de envío.
   - **Zona de acciones:** CTA primario ancho completo (`bg-blue-700`: **`Guardar, Aprobar y Enviar`** o **`Enviar Proforma por WhatsApp`**), acompañado debajo por botones en grilla (`Guardar cambios` / `Guardar borrador` y `PDF`).

---

### 5.5 Anatomía UI/UX de `CatalogProductSearchModal` (Buscador Opción C)

Diseñado bajo la estrategia **Opción C** para evitar que el `64.7%` del catálogo sin PVP (`27,246` de `42,087` SKUs) quede oculto al equipo comercial:

1. **Búsqueda y Filtros:** Input con `autoFocus`, debounce **`180ms`** + **`AbortController`**, selector de marcas (`32` marcas) y segmented control iniciado en **`Todos`**: `Todos` · `Con PVP (14,841)` · `Sin PVP (27,246)`.
2. **Resultados (`MODAL_PAGE_SIZE = 12`):**
   - **Con PVP (`Price > 0`):** Fondo blanco, badge `PVP` esmeralda, precio USD + unidad y botón **`Añadir`**.
   - **Sin PVP (`Price <= 0`):** Tinte ámbar suave (`border-amber-200 bg-amber-50/35`), badge **`Precio por cotizar`**, etiqueta `Por definir` y botón **`Añadir (sin PVP)`**.
   - **Descontinuado:** Usa `isDiscontinuedProductStatus(product.Status)` (`src/lib/product-status.ts`) mostrando badge rojo `Descontinuado` y `Sust: {SubstituteCode}` si existe sustituto.
3. **Multiselección en lote + Vía de escape:** El modal permanece abierto tras añadir (botón cambia a `Añadido (xN)` y el cierre muestra `Listo (N añadidos)`); si no hay coincidencias, ofrece `+ Añadir "{texto}" como ítem libre ($0.00)` con código `S/C`.

---

### 5.6 Usabilidad, Accesibilidad (WCAG AA) y Diseño Responsivo

- **Responsive Design:**
  - `ProformasWorkspace`: grilla `1` col (`< md`) -> `2` cols (`md`) -> `3` cols (`xl`), KPIs `2x2 -> 4`.
  - `ProformaEditorPage`: `1` columna apilada en móvil/tablet -> `8 + 4` columnas con rail financiero sticky en `lg+`; la tabla de productos conserva `overflow-x-auto` sin comprimir inputs numéricos ni steppers.
  - `ClientQuotationsDrawer`: panel lateral de ancho completo en móvil (`max-w-xl` en desktop).
- **Accesibilidad:** Diálogos con `role="dialog"` y cierre por `Escape`, grupos segmentados con `role="group"`, `aria-label` específicos por fila (`Cantidad fila N`, `Precio unitario fila N`, `Eliminar fila N`), confirmación inline de rechazo sin `window.confirm` y foco visible (`focus-visible:ring-2`).

---

## 6. Matriz de Validaciones, Edge Cases y Comportamiento del Sistema

| Escenario / Edge Case | Comportamiento exacto implementado |
|---|---|
| **Cliente posee múltiples proformas abiertas o históricas** | `ProformasWorkspace` agrupa todas en **1 tarjeta por cliente** con su `primaryQuote`; pulsar el botón `N versiones` abre `ClientQuotationsDrawer` con filtros `Todas`/`Activas`/`Históricas`. |
| **Acceso a `/proformas/[quoteNumber]` con número inexistente** | El Server Component renderiza una vista limpia de *Proforma no encontrada* con botón directo **`Volver a Proformas`** en lugar de fallar con error 500. |
| **Asesor intenta aprobar o enviar con algún ítem en `$0.00`** | El rail derecho muestra bloqueo explícito con icono `Lock` y deshabilita el CTA de envío/aprobación (también validado en `AgentePower`); sí permite **`Guardar cambios`** y **`PDF`**. |
| **Cliente tiene datos fiscales completos vs. placeholders (`N/A` / `POR DEFINIR`)** | `shouldStartClientExpanded` abre la Sección 1 colapsada (resumen limpio + `Editar cliente`) cuando los datos están completos y expandida automáticamente si falta RUC, ciudad, nombre o teléfono. |
| **Asesor emite o aprueba con ventana Meta 24h cerrada (`windowOpen === false`)** | El backend registra la versión oficial (`sent`), advierte `windowOpen = false` y `ProformaEditorPage` muestra `postEmitBanner` con **`Descargar PDF`** y **`Copiar texto WA`** listos para envío manual. |
| **Proforma ya enviada (`sent`), vencida (`expired`) o cerrada (`won`/`lost`/`rejected`/`superseded`)** | Se abre en solo lectura en `/proformas/[quoteNumber]` y expone **`Nueva versión editable`** hacia `/proformas/nueva?from=...` (creando versión `v+1` con `Origin = 'asesor'` y marcando la anterior como `superseded`). |
| **Usuario con rol `admin` intenta abrir rutas o APIs de proformas** | `requireRoleSession(request, ['advisor', 'sales_manager'])` responde **HTTP `403`**, preservando el aislamiento RBAC del rol administrativo. |
