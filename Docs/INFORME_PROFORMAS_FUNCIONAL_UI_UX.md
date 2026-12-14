# Informe Integral de Proformas: Arquitectura, Lógica de Filtros, RBAC, Funcionamiento y UI/UX

**Fecha de actualización:** 2026-12-14  
**Alcance:** Módulo completo de Proformas (CRM Next.js 16 + API `/api/proforma` + Backend .NET 8 `AgentePower` + SQLite WAL con modelo estricto de 3 estados documentales, trazabilidad de versiones en tabla plana y control de propiedad por asesor asignado).

---

## 1. Resumen Ejecutivo y Arquitectura General

El módulo de **Proformas** gestiona el ciclo completo de cotizaciones comerciales bajo un modelo documental estricto de **3 estados oficiales** (`pendiente`, `aprobado`, `anulado`), respaldado por la tabla inmutable `QuotationStatusHistory`, una **tabla plana (`1 fila = 1 proforma`)** en `/proformas` y reglas estrictas de **visibilidad vs. gestión** entre Gerencia Comercial (`sales_manager` / `supervisor`) y Asesores Comerciales (`advisor`).

### Principios estructurales vigentes
1. **Modelo estricto de 3 estados documentales en `Quotations.Status` (sin choques de estado):**
   - `pendiente` (ámbar): Proforma creada por la IA (`Origin = 'sistema'`, `AdvisorName = NULL`) o guardada manualmente sin emitir al cliente; editable en su totalidad.
   - `aprobado` (verde esmeralda): Proforma emitida formalmente al cliente (con precios válidos `> 0`, cálculo determinista e IVA explícito `0%` o `15%` en `AgentePower`); solo lectura, habilita `Nueva versión` y contabiliza en `Contacts.DealValue`.
   - `anulado` (gris neutro): Proforma cerrada documentalmente sin vigencia comercial por reemplazo (`superseded`), vencimiento automático fin de día Ecuador (`expired`) o anulación manual (`client_not_interested`, `client_new_quote`, `pending_abandoned`, `advisor_cancelled`).
   - **Cero terminología `borrador` ni escrituras legadas:** Se retiró el término `"borrador"` de respuestas WhatsApp, alertas, endpoints y UI del CRM (`ChatThread`, `LeadDetailsPanel`, `QuoteBuilderDrawer`, `ProformaEditorPage`). Asimismo, se eliminaron todas las rutas que escribían estados fuera del modelo (`POST /api/conversations/{customerNumber}/close-deal` en `AgentePower`, `UPDATE Quotations SET Status = 'won'|'lost'` en `PATCH /api/conversations/[number]`, y las escrituras `'draft'`/`'expired'` en `CRM/src/app/catalog/actions.ts`). El cierre comercial (`won`/`lost`) vive exclusivamente en `Contacts.Stage`.
2. **Tabla plana (`1 fila = 1 proforma`) y relaciones de versión:**
   - `GET /api/proforma` devuelve cada proforma como una fila independiente, eliminando el encadenamiento padre/sub-filas expandibles y eliminando los separadores diarios.
   - Cada fila muestra siempre su fecha de creación en la columna `CREADA` y enlaza su trazabilidad mediante `supersedesQuoteNumber` (*`Reemplaza a #...`*) y `supersededByQuoteNumber` (*`Reemplazada por #...`*), derivados directamente vía `JOIN` sobre `ParentQuoteId`.
3. **Propiedad comercial estricta (aislamiento total de clientes no asignados):**
   - **Gerente Comercial (`sales_manager` / `supervisor`):** visibilidad y gestión global sobre todos los contactos, chats, archivos multimedia, embudo, proformas y comandos. Único rol que asigna o reasigna clientes (`Contacts.AssignedAdvisor`), simula mensajes (`/api/whatsapp/simulate`) y puede usar `/pausar` y `/bot` por WhatsApp o anular proformas aprobadas desde WhatsApp.
   - **Asesor Comercial (`advisor`):** aislamiento estricto (**cero acceso de lectura ni escritura** a clientes no asignados). Tanto el CRM (`/`, `/pipeline`, `/proformas`, `/proformas/[quoteNumber]`, `/proformas/nueva`, `/api/conversations*`, `/api/pipeline`, `/api/proforma*`, `/api/media/*`, `catalog/actions.ts`) como WhatsApp (`/pendientes`, `/proformas`, `/ver`, `/historial`, `/aprobar`, `/rechazar`, `/r`, `/nota`) filtran y bloquean (`403 Forbidden`) cualquier cliente cuyo `Contacts.AssignedAdvisor` no corresponda al asesor autenticado. Sin asignación previa por Gerencia Comercial, el asesor ve `0` clientes y `0` proformas.
4. **Modern Web Guidance (estándares nativos del navegador):**
   - Menús `ESTADO`, `ASESOR` y `Desde – Hasta` implementados con `popover="auto"` + Invoker Commands (`commandfor` / `command="toggle-popover"`, fallback `popoverTarget`), `focusgroup="menu nomemory"`, `role="menuitemradio"` y CSS Anchor Positioning (`position-area`, `@starting-style`, `@supports not` fallbacks).
   - Tooltips declarativos de cabecera (`HeaderTooltip`) implementados con `popover="hint"` + `interestfor` (`OPEN_DELAY_MS = 180`, `CLOSE_DELAY_MS = 100`) y fallback automático.
   - Cero reemplazo de tabla por skeletons tras la carga inicial y reordenamiento instantáneo en memoria (`0ms`) cuando el conjunto completo cabe en la página actual (`total <= 10`) utilizando el comparador compartido `compareProformas` (`proforma-sort.ts`).

---

## 2. Inventario Técnico de Archivos e Impacto

| Capa | Archivo | Líneas | Responsabilidad principal |
| :--- | :--- | :---: | :--- |
| **Ruta SSR** | `CRM/src/app/proformas/page.tsx` | 10 | Entrada `/proformas` (renderiza `ProformasWorkspace`) |
| **Ruta SSR** | `CRM/src/app/proformas/nueva/page.tsx` | 66 | Entrada `/proformas/nueva` y `?from=...` con filtrado de contactos asignados y `canManage` |
| **Ruta SSR** | `CRM/src/app/proformas/[quoteNumber]/page.tsx` | 73 | Detalle/edición `/proformas/[quoteNumber]` con `canManage` por sesión e historial |
| **UI Lista** | `CRM/src/components/proformas/ProformasWorkspace.tsx` | 2,111 | Tabla plana 8 columnas, popovers nativos, chips, interruptor `Ocultar reemplazadas`, paginación |
| **UI Tooltip** | `CRM/src/components/proformas/HeaderTooltip.tsx` | 228 | Tooltip `popover="hint"` + `interestfor` + fallback JS/CSS Anchor |
| **UI Editor** | `CRM/src/components/proformas/ProformaEditorPage.tsx` | 1,769 | Editor/detalle en 4 modos + `Nueva versión` + modo solo lectura (`!canManage`) |
| **UI Modal** | `CRM/src/components/proformas/CancelProformaModal.tsx` | 270 | Diálogo nativo `<dialog>` para anulación obligatoria con motivo cerrado |
| **UI Modal** | `CRM/src/components/proformas/CatalogProductSearchModal.tsx` | 447 | Buscador catálogo (`MODAL_PAGE_SIZE = 12`, debounce `180ms`, `Todos`/`Con PVP`/`Sin PVP`) |
| **Helpers UI** | `CRM/src/lib/proforma-ui.ts` | 469 | Badges 3 estados, avatares pastel, totales contables, catálogo de anulación, fechas `UTC-5` |
| **Helpers SSR** | `CRM/src/lib/proforma-server.ts` | 194 | Consultas SSR de proforma, `QuotationStatusHistory`, padre, ventana Meta 24h y contactos |
| **Normalización** | `CRM/src/lib/proforma-normalize.ts` | 56 | Normalización de estado documental y clave canónica de asesor (`getAdvisorCanonicalKey`) |
| **Orden Compartido** | `CRM/src/lib/proforma-sort.ts` | 194 | Comparador único `compareProformas` (servidor + cliente), `PROFORMA_PAGE_SIZE = 10`, ciclo de 3 clics |
| **Motor Query** | `CRM/src/lib/proforma-query.ts` | 311 | Pipeline plano `executeFlatProformaQuery`, búsqueda global, rango manual, conteos facetados |
| **URL Sync** | `CRM/src/lib/proforma-url.ts` | 108 | `parseProformaUrlState` y `serializeProformaUrlState` (`?estado=&asesor=&desde=&hasta=&q=&orden=&pagina=`) |
| **Seguridad RBAC** | `CRM/src/lib/contact-access.ts` | 64 | `canUserManageContact` y `assertCanManageContact` (`403` si el cliente pertenece a otro asesor) |
| **API Lista/Alta** | `CRM/src/app/api/proforma/route.ts` | 1,117 | `GET` (alcance por rol + pipeline plano), `PATCH` y `POST` con `assertCanManageContact` |
| **API Detalle** | `CRM/src/app/api/proforma/[quoteNumber]/route.ts` | 549 | `GET` (`canManage`), `PATCH` (`pendiente`), `POST` (`aprobar`/`anular`) con validación de propiedad |
| **Server Actions** | `CRM/src/app/catalog/actions.ts` | 183 | Acciones de catálogo alineadas al modelo `pendiente`, `QuoteNumber` y `QuotationStatusHistory` |
| **Estilos** | `CRM/src/app/globals.css` | 213 | Reglas CSS Anchor Positioning, `interestfor` delays, `@starting-style` y fallbacks `@supports not` |
| **SQL Migración** | `AgenteVentasPower/migrations/001_proformas_3_estados.sql` | 188 | Creación idempotente de `QuotationStatusHistory`, 4 índices y migración de estados |
| **SQL Hotfix** | `AgenteVentasPower/migrations/002_hotfix_proformas_cleanup.sql` | 25 | Limpieza de `(Borrador IA)` en `AdvisorName` y reparación de `ReasonNote` en `superseded` |

*Total verificado en CRM (`wc -l`):* **8,432 líneas** en los 19 archivos de módulo/acceso + **213 líneas** en scripts SQL de migración (**8,645 líneas**), junto con los servicios .NET 8 en `AgentePower/` (`DatabaseService.cs`, `Program.cs`, `AdvisorCommandService.cs`, `QuotationApprovalService.cs`, `WebhookMessageProcessor.cs`).

---

## 3. Modelo de Datos, Ciclo Documental y Eliminación de Choques

### 3.1 Estados oficiales e historial (`QuotationStatusHistory`)
```mermaid
stateDiagram-v2
    [*] --> pendiente : "IA o Guardar como pendiente"
    [*] --> aprobado : "Creación manual + Enviar al cliente"
    pendiente --> aprobado : "Enviar al cliente / /aprobar (precios > 0)"
    pendiente --> anulado : "Anular proforma / /rechazar (motivo obligatorio)"
    aprobado --> anulado : "Anular / Expiración 23:59:59 EC / Nueva versión"
```

- **Catálogo cerrado de `ReasonCode` para `anulado`:**
  - `client_not_interested`: *Cliente no interesado*
  - `client_new_quote`: *Cliente solicitó nueva cotización*
  - `pending_abandoned`: *Pendiente sin respuesta / abandonada*
  - `advisor_cancelled`: *Cancelada por asesor*
  - `expired` (automático del sistema): *Vigencia vencida automáticamente*
  - `superseded` (automático al emitir nueva versión): *Reemplazada por la proforma `#<QuoteNumber>`*

### 3.2 Corrección de vencimiento en zona horaria Ecuador (`Fix 5b`)
Tanto `AgentePower` (`DatabaseService.ExpireOverdueQuotationsAsync`) como el CRM (`expireOverdueQuotationsAndRefreshDeals` en `db.ts`) evalúan `ValidUntil` usando el calendario de Ecuador (`UTC-5`):
```sql
(CASE WHEN length(trim(ValidUntil)) = 10 THEN trim(ValidUntil) ELSE date(ValidUntil, '-5 hours') END) < date('now', '-5 hours')
```
De esta forma, una proforma cuya vigencia cae el día `D` permanece válida hasta las `23:59:59` hora de Guayaquil y expira al inicio del día `D+1` Ecuador, registrando `aprobado -> anulado` (`ActorType = 'system'`, `ReasonCode = 'expired'`) y recalculando `Contacts.DealValue`.

### 3.3 Auditoría de choques de estado eliminados
1. **`AgentePower/Program.cs` & `QuotationApprovalService.cs`:** Se eliminó `POST /api/conversations/{customerNumber}/close-deal`, `CloseDealApiPayload`, `CloseDealAsync` y `UpdateQuotationOutcomeAsync`. Ningún endpoint .NET puede escribir `'won'` o `'lost'` en `Quotations.Status`.
2. **`CRM/src/app/api/conversations/[number]/route.ts` (`PATCH`):** Al marcar un contacto como `won` o `lost`, actualiza únicamente la tabla `Contacts` (`Stage`, `DealValue`, `LostReason`, `ClosedAt`) sin alterar `Quotations.Status`.
3. **`CRM/src/app/catalog/actions.ts` & `QuoteBuilderDrawer.tsx`:** `getQuotationsAction` delega la expiración a `expireOverdueQuotationsAndRefreshDeals(db)`, y `saveQuotationAction` valida sesión y propiedad (`assertCanManageContact`) guardando exclusivamente con `Status = 'pendiente'`, correlativo `QuoteNumber` (`YYYYMM000001`), `Origin = 'asesor'` e historial en `QuotationStatusHistory`.
4. **Saneamiento de `ReasonNote` y asesores:** `sanitizeUserReasonNote()` filtra notas internas heredadas de migración, y `normalizeAdvisorName()`/`getAdvisorCanonicalKey()` unifican variantes profesionales (`Ing.`, `Lcdo.`, etc.) anulando restos de `(Borrador IA)`.

---

## 4. Control de Acceso, Propiedad Comercial y Comandos WhatsApp (RBAC)

### 4.1 Matriz de permisos en CRM y WhatsApp

| Capacidad / Recurso | `sales_manager` / `supervisor` (Gerente Comercial) | `advisor` (Asesor Comercial) |
| :--- | :--- | :--- |
| **Ver y gestionar clientes / chats / adjuntos** (`/`, `/pipeline`, `/api/media/*`, `/pendientes`, `/historial`) | Todos | **Únicamente clientes asignados por Gerencia** (`0` acceso a chats/cards/archivos de otros asesores o de Gerencia; `403 Forbidden` en endpoints directos) |
| **Simular mensajes WhatsApp** (`/api/whatsapp/simulate`) | Exclusivo | Denegado (`403` y oculto en menú) |
| **Enviar mensajes / adjuntos, pausar o reactivar IA** | Todos | **Solo clientes asignados por Gerencia** (`403` / bloqueo en CRM y `/r`, `/nota`) |
| **Reasignar `Contacts.AssignedAdvisor`** | Exclusivo (`PATCH /api/conversations/[number]`) | Denegado (`403`) |
| **Bandeja y detalle `/proformas`** (`GET /api/proforma*`, SSR) | Todas las proformas del equipo | **Solo proformas de sus clientes asignados** (`403` y card de acceso restringido fuera de asignación) |
| **Crear / editar / enviar / anular proformas** | Todas | **Solo de clientes asignados por Gerencia** (`403` si el cliente pertenece a otro asesor) |
| **WhatsApp `/pausar` y `/bot` (`/activar`)** | Exclusivo | Denegado (para responder manualmente usa `/r`, que pausa la IA en sus clientes asignados) |
| **WhatsApp `/rechazar <num> <motivo>`** | `pendiente` y `aprobado` de todo el equipo (**motivo obligatorio**) | Solo `pendiente` de clientes asignados (**motivo obligatorio**) |
| **WhatsApp `/ganada` / `/perdida`** | **Eliminados** | **Eliminados** |
| **Asesor desactivado (`IsActive = 0`)** | Sin acceso ni fallback `.env` (`GetAuthorizedAdvisorAsync`) | Sin acceso ni fallback `.env` |

### 4.2 Comandos WhatsApp vigentes y control explícito de IVA
- **`/aprobar <num_proforma> <0%|15%> [desc %]`:** Obliga a indicar explícitamente si la proforma se emite **con IVA (`15%`)** o **sin IVA (`0%`)**, más descuento opcional (`desc <porcentaje>` hasta `MaxDiscountPercent` del perfil). Ejemplos: `/aprobar 202612000010 15%`, `/aprobar 202612000010 0%`, `/aprobar 202612000010 15% desc 10`.
- **Notificaciones de proforma generada por IA (`NotifyAdvisorDraftAsync`):** El PDF pendiente y la alerta operativa se envían al número configurado en `ADVISOR_WHATSAPP_NUMBER` informando siempre de forma explícita si la proforma incluye IVA (`incl. IVA 15%` / `Con IVA (15%)`) o es sin IVA (`sin IVA (0%)`), tanto en caption de PDF como en plantilla/texto, `/proformas`, `/ver` y confirmación de `/aprobar`.

---

## 5. Lógica Detallada de Filtros, Tabla Plana y Funcionamiento

### 5.1 Estado inicial al ingresar a `/proformas`

| Control / Parámetro | Estado inicial | Valor por defecto (`proforma-url.ts` / `proforma-sort.ts`) | Comportamiento visible |
| :--- | :--- | :--- | :--- |
| **Filtro de fechas (`Fecha`)** | **Inactivo** | `dateMode = 'all'`, `from = null`, `to = null` | Muestra **todas las proformas** históricas dentro del alcance del rol. Sin chips ni presets de 5/30 días activos por defecto. |
| **Orden (`CREADA`)** | **Activo** | `sortKey = 'created_desc'` | Columna `CREADA` marcada con `aria-sort="descending"` e icono `<ArrowDown>` azul. |
| **Filtro `ESTADO`** | Inactivo (`Todos`) | `statusFilter = 'all'` | Incluye `pendiente`, `aprobado` y `anulado`. |
| **Filtro `ASESOR`** | Inactivo (`Todos`) | `advisorFilter = 'all'` | Incluye todos los asesores y `Sin asignar`. |
| **Buscador (`/`)** | Inactivo | `searchInput = ''` | Caja vacía con hint `/`; al escribir dispara búsqueda global (`debounce 300ms`). |
| **Interruptor `Ocultar reemplazadas`** | Apagado | `hideSuperseded = false` | Muestra también proformas `anulado` por `superseded` (con estilo atenuado). |
| **Paginación** | Página 1 | `page = 1`, `PROFORMA_PAGE_SIZE = 10` | 10 proformas por página sin separadores de día. |
| **Sincronización URL** | Limpia | Sin query params cuando está en estado inicial | Cualquier cambio de filtro, orden o página actualiza `?estado=&asesor=&desde=&hasta=&q=&orden=&reemplazadas=&pagina=`. |

### 5.2 Pipeline de evaluación en `GET /api/proforma` (`executeFlatProformaQuery`)

```mermaid
flowchart TD
    A["1. RBAC y Expiración Ecuador UTC-5"] --> B["2. Carga filas planas Quotations + JOIN ParentQuoteId"]
    B --> C["3. Filtro Alcance Asesor (si role = advisor)"]
    C --> D["4. Interruptor hideSuperseded"]
    D --> E["5. Buscador global (CustomerName, QuoteNumber, CustomerNumber, RUC, ItemsJson)"]
    E --> F["6. Filtro Fecha manual (solo si el usuario definió Desde/Hasta)"]
    F --> G["7. Facetas cruzadas ESTADO (sin filtrar ESTADO) y ASESOR (sin filtrar ASESOR)"]
    G --> H["8. Filtros ESTADO y ASESOR"]
    H --> I["9. Comparador único compareProformas + Paginación (10 por página)"]
```

- **Conteos facetados sin pantallas vacías:** `facets.statuses` se calcula aplicando búsqueda + fecha manual + asesor (excluyendo estado), y `facets.advisors` aplicando búsqueda + fecha manual + estado (excluyendo asesor). Así, cada contador refleja exactamente cuántas filas existirán al hacer clic.
- **Ordenamiento en 4 columnas ordenables:**
  1. **`CREADA`:** alterna `created_desc` <-> `created_asc`.
  2. **`CLIENTE`:** ciclo de 3 clics `client_asc` -> `client_desc` -> `created_desc` (`Intl.Collator('es', { numeric: true, sensitivity: 'base' })`).
  3. **`VIGENCIA`:** ciclo de 3 clics `validity_asc` -> `validity_desc` -> `created_desc`. Jerarquía `getValidityRank`: `0` (`aprobado` con `ValidUntil`) -> `1` (`aprobado` sin fecha) -> `2` (`pendiente`) -> `3` (`anulado`, siempre al final ordenadas por `ClosedAt || ValidUntil`).
  4. **`TOTAL USD`:** ciclo de 3 clics `total_desc` -> `total_asc` -> `created_desc`. Filas sin precio (`allPricesMissing` o `TotalAmount <= 0`) permanecen **siempre al final** en ambas direcciones.
- **Optimización `0ms`:** Cuando `total <= PROFORMA_PAGE_SIZE` (`10`) y todas las filas están en memoria, ordenar ejecuta `compareProformas` directamente en cliente sin peticiones HTTP.
- **Acciones separadas de reinicio:** `Limpiar filtros` (aparece solo con filtros activos: estado, asesor, búsqueda, rango manual o `hideSuperseded`) y `Restablecer orden` (aparece solo cuando `sortKey !== 'created_desc'`).

---

## 6. Diseño Visual, Pantallas del Editor y Modales

### 6.1 Tabla principal (`/proformas`)
- **8 columnas fijas (`<colgroup>`):** `CLIENTE | PROFORMA | CREADA | ESTADO | VIGENCIA | ASESOR | TOTAL USD | ACCIONES`.
- Bajo el `#QuoteNumber` de la columna `PROFORMA` se muestran enlaces compactos clicables cuando aplica (`Reemplaza a #...` / `Reemplazada por #...`).
- **Acciones por estado:** `Revisar` (azul primario) en `pendiente`; `Ver` + `PDF` (neutros) en `aprobado` y `anulado`.

### 6.2 Editor y Detalle (`/proformas/nueva` y `/proformas/[quoteNumber]`)
Layout responsivo de **12 columnas** (`8` principal + `4` rail derecho *sticky*) con 4 modos + `Nueva versión`:
1. **Nueva Proforma (`/proformas/nueva`):** para `advisor`, el selector precarga únicamente los clientes asignados por Gerencia. Botones `Enviar al cliente` y `Guardar como pendiente`.
2. **Nueva versión (`/proformas/nueva?from=[quoteNumber]`):** disponible solo desde `aprobado` y cuando `canManage === true`; al enviar al cliente pasa automáticamente la proforma padre a `anulado` (`superseded`).
3. **Pendiente (`/proformas/[quoteNumber]`):** editable si `canManage === true`; candado ámbar en `Enviar al cliente` si hay ítems en `$0.00`; enlace discreto `Anular proforma`.
4. **Aprobado / Anulado (`/proformas/[quoteNumber]`):** solo lectura con línea de tiempo `Historial de estados`. En `Aprobado` (si `canManage === true`) habilita `Nueva versión` y `Anular proforma`; en `Anulado` muestra banner informativo con el motivo real sin jerga interna. Si `canManage === false`, muestra banner de solo lectura y deshabilita edición, envío, nueva versión y anulación.

### 6.3 Modales de Soporte
- **`CancelProformaModal.tsx`:** `<dialog>` nativo (`max-w-[420px]`), 4 motivos cerrados (`CANCEL_REASON_OPTIONS`), nota opcional y llamada `POST /api/proforma/[quoteNumber]`.
- **`CatalogProductSearchModal.tsx`:** búsqueda en catálogo (`MODAL_PAGE_SIZE = 12`, debounce `180ms`, `AbortController`, filtro `Todos`/`Con PVP`/`Sin PVP`) con selección múltiple en lote.
