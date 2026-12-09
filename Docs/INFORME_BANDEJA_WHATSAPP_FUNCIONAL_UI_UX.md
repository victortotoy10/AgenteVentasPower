# Informe Técnico, Funcional y de Diseño UI/UX: Módulo Bandeja WhatsApp (`/`)

**Sistema:** Power ElectriMK CRM (`Next.js 16.4.6` + `React 19` + `Tailwind CSS v4` + `SQLite WAL`) integrado con `AgentePower` (`.NET 8` + `Google Gemini` + `Meta WhatsApp Cloud API`)  
**Fecha de actualización:** 2026-12-08  
**Ruta principal:** `/` (centro operativo diario de conversaciones WhatsApp, atención híbrida IA/Humano y seguimiento comercial)

---

## 1. Resumen Ejecutivo y Propósito del Módulo

La vista **`/` (Bandeja WhatsApp)** concentra la operación comercial en tiempo real de **Power ElectriMK S.A.S.** Permite a los asesores comerciales y a la Gerencia Comercial supervisar conversaciones entrantes y salientes de WhatsApp, alternar el control entre el **Agente IA (Gemini)** y la **atención humana**, consultar el catálogo técnico sin exponer precios internos erróneos, aprobar o emitir borradores de proformas generados en el hilo, y mantener actualizada la ficha fiscal y comercial del prospecto sin fricción.

### Inventario de Archivos del Módulo

| Capa | Archivo | Responsabilidad principal |
|---|---|---|
| **Ruta App Router** | `CRM/src/app/page.tsx` | Punto de entrada `/` (carga `InboxWorkspace` dentro de `AppShell`). |
| **Shell y Navegación** | `CRM/src/components/layout/AppShell.tsx` · `SidebarNav.tsx` | Chasis unificado `bg-[#F4F5F7]`, sidebar colapsable (`64px` <-> `216px`), sesión e inactividad (`15s` local / heartbeat `2 min`). |
| **Notificaciones UI** | `CRM/src/components/ui/ToastBanner.tsx` | Sistema no bloqueante de toasts en reemplazo total de `window.alert`. |
| **Orquestador Inbox** | `CRM/src/components/inbox/InboxWorkspace.tsx` | Estado maestro, deep-link `?chat=`, polling silencioso cada `8000ms` con firma anti-parpadeo, coordinación de vista móvil. |
| **Lista de Chats** | `CRM/src/components/inbox/ConversationList.tsx` | Buscador instantáneo, 4 tabs primarios (`Todos`, `Sin leer`, `Humano`, `Proformas`), filtros secundarios y menú `Simular`. |
| **Hilo de Chat** | `CRM/src/components/inbox/ChatThread.tsx` | Cabecera con control IA/Humano, `Retomar IA`, banner de proforma pendiente con bloqueo `$0.00`, burbujas y adjuntos multimedia. |
| **Compositor** | `CRM/src/components/inbox/ChatComposer.tsx` | Textarea autoexpandible, indicador de ventana Meta 24h, botón `Catálogo técnico`, adjuntar archivos y CTA único `Enviar`. |
| **Ficha del Prospecto** | `CRM/src/components/inbox/LeadDetailsPanel.tsx` | Inspector plano en 4 secciones con autoguardado (`700ms` + flush en `onBlur`/cierre/cambio de chat), datos fiscales y cierre comercial. |
| **Catálogo Técnico UI** | `CRM/src/components/inbox/ProductPickerModal.tsx` | Modal responsivo (Bottom Sheet en `< sm`) con Vista 1 Catálogo Técnico sin precios y Vista 2 Sustitutos del producto. |
| **Tarjeta Confirmación** | `CRM/src/components/products/SelectedProductCard.tsx` | Patrón compartido *Input-to-Card Swap* para confirmación visual del sustituto elegido en Vista 2. |
| **Métricas Puras** | `CRM/src/lib/inbox-metrics.ts` | Funciones puras: `parseSqliteUtc`, `computeMeta24hWindow`, `computeAutoResumeRemaining`, `inspectQuotationItems`, `pickPrimaryQuotation`. |
| **APIs de Bandeja** | `CRM/src/app/api/conversations/route.ts` · `[number]/route.ts` · `media/route.ts` · `resume-bot/route.ts` | Lista auto-sincronizada, detalle de conversación, envío de texto/media, pausa/reactivación de bot, edición de ficha y trazabilidad de proformas. |
| **Motor .NET 8** | `AgentePower/Services/BotResumeService.cs` · `WebhookMessageProcessor.cs` · `DatabaseService.cs` | Webhook Meta, inferencia Gemini, auto-reactivación tras `HUMAN_MODE_AUTO_RESUME_HOURS` (`4h`) con limpieza de `HandoffReason` y esquema SQLite compartido. |

---

## 2. Arquitectura General y Flujo End-to-End

El frontend Next.js y el servicio `AgentePower` (`.NET 8`, puerto interno `5252`) comparten una sola base de datos **SQLite en modo `WAL`** (`agente_ventas.db`).

```mermaid
flowchart LR
    WA["Cliente WhatsApp"] <--> META["Meta Cloud API"]
    META <--> NET["AgentePower (.NET 8 :5252)"]
    NET --> AUTO["Auto-Resume 4h / BotResumeService"]
    AUTO <--> DB[("SQLite Compartido agente_ventas.db (WAL)")]
    NET <--> DB
    CRM["CRM Bandeja WhatsApp (Next.js 16 /)"] <--> DB
    CRM -- "Envio WhatsApp / Media / Aprobacion (X-Api-Key)" --> NET
```

### Principios Arquitectónicos Clave

1. **Polling silencioso anti-parpadeo (`8000ms`):** `InboxWorkspace.tsx` consulta `GET /api/conversations` y `GET /api/conversations/[number]` cada `8000ms`, comparando firmas serializadas de conversaciones, mensajes y proformas para evitar re-renders innecesarios y saltos visuales en `ChatThread`.
2. **Cero alertas fantasma de escalamiento (`HandoffReason`):** Tanto en SQLite (`db.ts`), como en `GET/PATCH /api/conversations` y en el flujo de auto-reactivación de `AgentePower` (`BotResumeService.cs` y `WebhookMessageProcessor.cs`), siempre que `BotActive === 1`, `HandoffReason` se proyecta como `null` y se limpia en `ConversationSettings` al reactivar la IA.
3. **Eliminación de placeholders sintéticos:** La auto-sincronización de números huérfanos desde `ChatHistory` inserta `''` en `Contacts.Company` (migrando cualquier registro legado `'Cliente WhatsApp Directo'` a `''`), evitando mostrar etiquetas artificiales en lista y cabecera.
4. **Aislamiento estricto RBAC:**
   - El rol `admin` recibe HTTP `403` en todas las rutas comerciales de conversaciones y productos.
   - Solo `sales_manager` puede reasignar `AssignedAdvisor` desde `LeadDetailsPanel`, aprobar sustitutos de inmediato desde `ProductPickerModal` y visualizar el badge de sustituciones pendientes en `SidebarNav`.
5. **Sidebar unificado y acoplable en todas las rutas:** `AppShell.tsx` y `SidebarNav.tsx` mantienen un único panel lateral desktop `bg-[#F4F5F7]` con borde `border-slate-200`, alternable entre `w-[216px]` y `w-16` (`64px`) mediante el botón en cabecera o `Ctrl+B` / `Cmd+B`, persistido en `localStorage` (`powerelectrimk_sidebar_collapsed`).

---

## 3. Modelo de Datos, Métricas y Lógica de Negocio

### 3.1 Tablas SQLite Utilizadas por la Bandeja

| Tabla | Columnas clave para `/` | Regla de negocio aplicada |
|---|---|---|
| `Contacts` | `CustomerNumber`, `Name`, `Company`, `ClientRuc`, `ClientCity`, `Stage`, `DealValue`, `InternalNotes`, `AssignedAdvisor`, `UnreadCount`, `LastMessage`, `LastInteraction` | `ClientRuc` y `ClientCity` se migran idempotente en `db.ts` y `DatabaseService.cs`. `DealValue` se recalcula por proformas activas cuando `HasActiveQuotes` es verdadero. |
| `ConversationSettings` | `CustomerNumber`, `BotActive`, `HandoffReason`, `UpdatedAt` | `BotActive = 1` limpia `HandoffReason = NULL`. Si `BotActive = 0`, corre ventana de auto-reactivación de `4h` (`HUMAN_MODE_AUTO_RESUME_HOURS`). |
| `ChatHistory` | `Id`, `CustomerNumber`, `Role` (`user` \| `model` \| `agent`), `MessageText`, `Timestamp`, metadatos media | Respaldo histórico cronológico; alimenta ventana de 24h desde el último mensaje `Role = 'user'`. |
| `Quotations` | `Id`, `QuoteNumber`, `CustomerNumber`, `Status`, `TotalAmount`, `ItemsJson`, `ValidUntil`, `CreatedAt` | Soporta tarjetas de aprobación rápida, bloqueo de precios `$0.00` y aviso preventivo de cierre automático. |

### 3.2 Cálculo Determinista en `src/lib/inbox-metrics.ts`

Todas las métricas temporales y de cotizaciones se centralizan en funciones puras compartidas por los endpoints de conversaciones:

- **`parseSqliteUtc(ts)`:** Normaliza timestamps SQLite (`YYYY-MM-DD HH:MM:SS`) e ISO UTC a `Date` válida en UTC.
- **`computeMeta24hWindow(lastUserTimestamp, now)`:** Calcula si la ventana gratuita de atención de Meta (`24 horas`) sigue abierta (`windowOpen`), los minutos restantes (`windowRemainingMinutes`) y las horas transcurridas desde el último mensaje del cliente.
- **`computeAutoResumeRemaining(botActive, updatedAt, resumeHours = 4)`:** Devuelve los minutos restantes hasta que el bot retome el control automáticamente cuando el chat está en modo `Humano`.
- **`inspectQuotationItems(itemsJson)`:** Analiza `ItemsJson` y detecta `itemsCount`, `hasUnpricedItems` y `unpricedCount` (`UnitPrice <= 0`).
- **`pickPrimaryQuotation(quotations)`:** Prioriza la cotización más relevante para mostrar en el inspector entre los estados activos (`pending_approval`, `sent`, `draft`).

### 3.3 Gobernanza de `DealValue` y Trazabilidad de Proformas

`GET /api/conversations/[number]` expone contratos exactos consumidos por `InboxWorkspace` y `LeadDetailsPanel`:
- **`primaryActiveQuotation` (`Quotation | null`):** Proforma principal vigente en curso.
- **`totalQuotesCount` (`number`):** Total de proformas históricas asociadas al contacto (alimenta acceso a historial).
- **`closableQuotationNumber` (`string | null`) y `closableQuotationStatus` (`'pending_approval' | 'sent' | null`):** Permiten mostrar exactamente qué proforma será cerrada al marcar el negocio como `Ganada` o `Perdida`.
- **Bloqueo de `DealValue`:** Cuando `contact.HasActiveQuotes === true`, el monto en USD queda en solo lectura en el inspector con icono de candado para evitar desincronización frente al total real de las proformas activas.

---

## 4. Contratos de API y Flujos Secuenciales

### 4.1 Endpoints del Módulo `/`

| Endpoint | Método | Propósito | Reglas clave |
|---|---|---|---|
| `/api/conversations` | `GET` | Lista de conversaciones ordenadas | Auto-sincroniza contactos desde `ChatHistory` con `Company = ''`; proyecta `HandoffReason = null` cuando `BotActive === 1`; entrega `WindowOpen` y contadores de proformas. |
| `/api/conversations/[number]` | `GET` | Ficha completa, mensajes y proformas | Devuelve contacto enriquecido, historial de mensajes, `primaryActiveQuotation`, `closableQuotationNumber`, `closableQuotationStatus`, `totalQuotesCount` y `advisorRole`. |
| `/api/conversations/[number]` | `PATCH` | Actualiza ficha o estado `BotActive` | Autoguarda `Name`, `Company`, `ClientRuc`, `ClientCity`, `Stage`, `DealValue` (si no está bloqueado), `InternalNotes`, `AssignedAdvisor` (solo `sales_manager`). Si `botActive` pasa a `1`, ejecuta `HandoffReason = NULL`. |
| `/api/conversations/[number]` | `POST` | Envía mensaje de texto del asesor | Pausa el bot si aplica, registra mensaje `agent` y reporta `windowOpen` + `warning` de ventana Meta 24h. |
| `/api/conversations/[number]/media` | `POST` | Envía imagen o documento adjunto | Valida archivo multipart, reenvía vía `AgentePower` a Meta API y retorna estado `windowOpen` + `warning`. |
| `/api/conversations/[number]/resume-bot` | `POST` | Reactiva el bot Gemini manualmente | Restablece `BotActive = 1` y limpia `HandoffReason = NULL`. |
| `/api/products/[code]/substitutes` | `GET/POST/DELETE` | Consulta y propuesta de sustitutos desde Vista 2 | `sales_manager` publica `approved` de inmediato; `advisor` crea propuesta `pending` para revisión en `/productos`. |

### 4.2 Flujos Secuenciales Principales

#### A) Ciclo Handoff IA ↔ Humano, Ventana Meta 24h y Autoguardado

```mermaid
sequenceDiagram
    actor Cliente as "Cliente WhatsApp"
    participant NET as "AgentePower (.NET 8)"
    participant DB as "SQLite WAL"
    actor Asesor as "Asesor / Gerente"
    participant CRM as "InboxWorkspace (/)"

    Cliente->>NET: "Escribe consulta compleja o pide asesor"
    NET->>DB: "Guarda ChatHistory (user) y ConversationSettings (BotActive=0, HandoffReason)"
    CRM->>DB: "Polling 8000ms GET /api/conversations"
    CRM-->>Asesor: "Muestra chat en tab Humano + motivo escalamiento + reloj 24h"
    Asesor->>CRM: "Edita ClientRuc / ClientCity / Notas en LeadDetailsPanel"
    CRM->>DB: "Autosave 700ms / onBlur PATCH /api/conversations/[number]"
    Asesor->>CRM: "Pulsa Enviar en ChatComposer"
    CRM->>NET: "Envia mensaje WhatsApp (valida ventana 24h)"
    alt "Pasan 4h sin intervencion o pulsa Retomar IA"
        NET->>DB: "BotActive = 1 y HandoffReason = NULL"
    end
```

#### B) Selección Técnica y Propuesta de Sustitutos (`ProductPickerModal`)

```mermaid
sequenceDiagram
    actor Usuario as "Asesor / Gerente Comercial"
    participant Picker as "ProductPickerModal (Vista 1 y Vista 2)"
    participant API as "CRM /api/products"

    Usuario->>Picker: "Pulsa Catálogo técnico en ChatComposer"
    Picker->>API: "GET /api/products (Vista 1 sin precios)"
    alt "Producto tiene reemplazos o pulsa Ver sustitutos"
        Usuario->>Picker: "Entra a Vista 2: Sustitutos del producto"
        Picker->>API: "GET /api/products/[code]/substitutes"
        Usuario->>Picker: "Busca SKU sustituto y selecciona candidato activo"
        Picker-->>Usuario: "Reemplaza input por SelectedProductCard (Input-to-Card Swap)"
        Usuario->>Picker: "Pulsa Agregar a lista / Enviar propuesta"
        Picker->>API: "POST /api/products/[code]/substitutes"
        API-->>Picker: "approved (sales_manager) o pending (advisor)"
    else "Inserta ficha tecnica en mensaje"
        Usuario->>Picker: "Selecciona producto en Vista 1"
        Picker-->>Usuario: "Inserta marca, nombre, SKU y ficha tecnica (sin precio) en ChatComposer"
    end
```

---

## 5. Especificación Completa de UI/UX

### 5.1 Design System y Tokens Visuales del Inbox

- **Chasis exterior (`/`):** Fondo gris neutro `#F4F5F7` (`bg-[#F4F5F7]`) con `p-2` (`8px`) y `gap-2` (`8px`) en escritorio (`lg+`), separando los paneles en contenedores blancos limpios (`rounded-xl border border-slate-200 bg-white`).
- **Tipografía (`next/font/google`):**
  - `Inter` (`font-sans`) para mensajes, etiquetas, navegación y formularios.
  - `JetBrains Mono` (`font-mono tabular-nums`) obligatoria en montos USD, teléfonos, RUC, SKUs, marcas horarias, contadores, reloj de ventana 24h y `#QuoteNumber`.
- **Paleta de acciones y estados:**
  - **CTA Primario único en el chat:** `bg-blue-700 hover:bg-blue-800 text-white` (`#1D4ED8`) reservado exclusivamente al botón **`Enviar`**.
  - **Aprobación / Venta Ganada:** `bg-emerald-700 hover:bg-emerald-800 text-white`.
  - **Bot IA (Gemini):** Tonos suaves `purple-50` / `border-purple-200` / `text-purple-800` + icono `Bot`.
  - **Asesor Humano / Atención:** Tonos `amber-50` / `border-amber-200` / `text-amber-800` + icono `UserCheck`.
  - **Regla de limpieza visual:** Cero `window.alert` (solo `ToastBanner`), cero emojis Unicode y cero flechas Unicode en controles; iconografía exclusiva de `lucide-react` (`strokeWidth={1.75}`).

### 5.2 Anatomía UI/UX de los Paneles de `/`

1. **Lista de Conversaciones (`ConversationList.tsx`):**
   - Cabecera compacta con contador total (`font-mono tabular-nums`), botón **`Refrescar`** y menú secundario (`Simular` mensaje entrante para pruebas).
   - Barra de búsqueda (`Buscar conversación por cliente u obra`) acompañada de botón popover de filtros secundarios (**Solo Bot IA** y **Prioridad alta**, con punto indicador azul cuando hay filtros activos).
   - **4 pestañas de estado principales:** `Todos` · `Sin leer` (`UnreadCount > 0`) · `Humano` (`BotActive === 0`) · `Proformas` (con proformas pendientes o activas).
   - Cada fila muestra nombre real (sin fallback artificial de empresa), hora tabulada, pill azul de no leídos, icono de prioridad alta, vista previa de último mensaje, badge IA/Humano y monto `DealValue` en `font-mono`.

2. **Hilo de Conversación (`ChatThread.tsx`):**
   - Cabecera sticky con botón volver en móvil (`< md`), avatar de iniciales, datos del contacto, menú de control **`Bot Gemini Activo` <-> `Asesor Humano`** + acción **`Retomar IA`** cuando el chat está en modo humano, y botón para abrir/ocultar la ficha lateral.
   - **Banner contextual de proforma pendiente:** Cuando existe una proforma `pending_approval`, muestra `#QuoteNumber`, total y botón rápido **`Aprobar y enviar`** (`bg-emerald-700`), bloqueando automáticamente con mensaje explicativo si existen ítems sin precio (`$0.00`).
   - Área scrollable con detección `isAtBottomRef` (auto-scroll inteligente al cambiar de chat o recibir mensaje si el asesor está al final) y botón flotante para bajar al último mensaje.
   - Burbujas diferenciadas por actor (`user` blanco a la izquierda; `model` púrpura suave a la derecha; `agent` azul/neutro a la derecha) con soporte visual y descarga de adjuntos multimedia (`/api/media/...`).

3. **Compositor de Mensajes (`ChatComposer.tsx`):**
   - Banner superior de advertencia cuando la **ventana de 24h de Meta** está cerrada (`windowOpen === false`), informando al asesor sobre el bloqueo de mensajes libres.
   - Chip en barra inferior del compositor mostrando el tiempo restante de ventana (`windowRemainingMinutes`) en tono normal, ámbar de aviso cuando faltan `<= 240 min` (`4h`) o estado `24h cerrada`.
   - Chip de archivo adjunto previo al envío (muestra nombre y tamaño en KB + botón `Quitar archivo adjunto`).
   - Botones operativos secundarios (**`Catálogo técnico`** y **`Adjuntar`**) a la izquierda; botón primario **`Enviar`** (`bg-blue-700`) a la derecha.

4. **Inspector Lateral Derecho (`LeadDetailsPanel.tsx`):**
   - Diseño de **inspector plano en 4 secciones** sin acordeones innecesarios, con estado inline discreto de autoguardado (*Guardando...* / *Guardado* / error):
     - **Sección A — Identidad y Asignación:** Nombre, empresa, etapa comercial (`1. Nuevo Prospecto` a `6. Perdida / Descartada`), notas de escalamiento si aplica y selector `AssignedAdvisor` (editable solo para `sales_manager`).
     - **Sección B — Datos Fiscales y Comerciales:** Campos con autoguardado debounce **`700ms`** + `flushPending` en `onBlur`, cierre de panel o cambio de chat: `ClientRuc`, `ClientCity`, `DealValue` (bloqueado con candado cuando `HasActiveQuotes === true`) y `InternalNotes`.
     - **Sección C — Proformas:** Tarjeta de `primaryActiveQuotation` con badge de estado, `#QuoteNumber`, total USD y enlace al historial (`totalQuotesCount` proformas).
     - **Sección D — `RESULTADO COMERCIAL`:** Botones **`Ganada`** (`bg-emerald-700`) y **`Perdida`** (despliega selector rápido de motivos de pérdida `LOST_REASONS`). Cuando existe `closableQuotationNumber`, muestra aviso explícito: *"Al cerrar se actualizará también la proforma `#...`."*

5. **Catálogo Técnico y Sustitutos (`ProductPickerModal.tsx`):**
   - **Vista 1 (`Catálogo Técnico`):** Búsqueda FTS5 + B-Tree (`180ms` debounce + `AbortController`), filtro por marca y paginación de `12` resultados. Muestra marca, `Code` en `font-mono`, stock/estado con unidad y familia; **nunca muestra precios** para evitar cotizaciones improvisadas sin proforma.
   - **Vista 2 (`Sustitutos del producto`):** Permite insertar un sustituto aprobado en el chat o agregar/proponer uno nuevo.
   - **Confirmación visual *Input-to-Card Swap*:** Al elegir un producto sustituto del desplegable (donde los productos `Descontinuado` quedan deshabilitados), el `<input>` se sustituye por **`<SelectedProductCard />`** mostrando marca, SKU `font-mono`, `ProductStockStatusPill` con stock y unidad, familia, nombre comercial, micro-avisos y botón **`Cambiar`** (que limpia y devuelve el foco a `subSearchInputRef`). El CTA (`Agregar a lista` / `Enviar propuesta`) permanece deshabilitado hasta confirmar un producto válido.

### 5.3 Diseño Responsivo (`360×800px` Honor X8) y Accesibilidad

- **Navegación Maestro-Detalle en móvil (`< md`):** Alternancia limpia sin solapamientos entre lista de chats, hilo activo con botón volver, e inspector lateral como panel superpuesto accesible desde la cabecera del hilo.
- **Adaptación de `ProductPickerModal` en `< sm`:** Adopta formato **Bottom Sheet** (`m-0! mt-auto! w-full! max-h-[88dvh]! rounded-t-2xl`) con indicador visual de arrastre (`w-9 h-1 rounded-full bg-slate-300`), filas apiladas legibles a `360px` y botón toggle en Vista 2 (`Agregar sustituto manual` / `Proponer sustituto`) para evitar que el teclado virtual tape la lista de sustitutos aprobados.
- **Accesibilidad:** Roles `dialog`, atributos `aria-label` descriptivos en cada botón iconográfico, controles táctiles mínimos (`min-h-[36px]` / `h-9`), contraste AA sobre superficies claras y foco visible con `focus-visible:ring-2`.

---

## 6. Matriz de Validaciones, Edge Cases y Comportamiento del Sistema

| Escenario / Edge Case | Comportamiento exacto implementado |
|---|---|
| **Asesor cambia de conversación con edición pendiente en `LeadDetailsPanel`** | `flushPending` dispara el `PATCH` pendiente sobre el número anterior antes de cargar los datos del nuevo contacto, evitando pérdida de cambios en `ClientRuc`, `ClientCity` o `InternalNotes`. |
| **Bot IA se reactiva automáticamente (4h) o manualmente (`Retomar IA`)** | `BotActive` pasa a `1` y `HandoffReason` se limpia a `NULL` en `ConversationSettings` (tanto en `.NET 8` como en CRM), desapareciendo de la pestaña `Humano` y de alertas fantasma. |
| **Contacto tiene proforma activa (`HasActiveQuotes === true`)** | El campo `DealValue` en `LeadDetailsPanel` permanece bloqueado en solo lectura; al marcar `Ganada` o `Perdida`, se informa explícitamente qué `#QuoteNumber` (`closableQuotationNumber`) se cerrará junto al lead. |
| **Asesor intenta aprobar proforma con ítem en `$0.00` desde `ChatThread`** | El botón/banner bloquea la aprobación directa y alerta al usuario sin recargar la página mediante `ToastBanner`, orientando a completar precios en `/proformas`. |
| **Cliente lleva `>= 24h` sin escribir (`windowOpen === false`)** | `ChatComposer` muestra banner superior y chip `24h cerrada`; si se intenta enviar mensaje libre o media, el backend reporta el `warning` de ventana Meta 24h sin romper la sesión. |
| **Usuario escribe texto parcial en Vista 2 de `ProductPickerModal` sin elegir candidato** | El botón `Agregar a lista` / `Enviar propuesta` permanece deshabilitado hasta seleccionar un producto activo del desplegable y confirmar su tarjeta `<SelectedProductCard />`; candidatos `Descontinuado` están bloqueados. |
