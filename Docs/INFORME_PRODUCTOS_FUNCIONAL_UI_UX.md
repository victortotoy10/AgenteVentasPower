# Informe Técnico, Funcional y de Diseño UI/UX: Módulo de Productos y Sustituciones (`/productos`)

**Sistema:** Power ElectriMK CRM (`Next.js 16.4.6` + `React 19` + `Tailwind CSS v4` + `SQLite WAL`) integrado con `AgentePower` (`.NET 8`)  
**Fecha de actualización:** 2026-12-08  
**Ruta principal:** `/productos` (acceso exclusivo para rol `sales_manager` — Gerencia Comercial)

---

## 1. Resumen Ejecutivo y Propósito del Módulo

El módulo **`/productos`** centraliza la administración maestra del catálogo eléctrico de **Power ElectriMK S.A.S.** (**`42,087` SKUs**, **`32` marcas**, **`439` familias**, **`14,841` ítems con PVP** y **`27,246` ítems sin PVP asignado**) junto con la gobernanza completa de **Sustituciones de Productos** (`ProductSubstitutes` y su auditoría `ProductSubstituteEvents`).

El diseño del módulo garantiza tres pilares operativos:
1. **Fuente única de verdad de estados (`src/lib/product-status.ts`):** Mantiene coherencia exacta entre base de datos, API, filtros de búsqueda, tabla del catálogo y formularios de creación/edición.
2. **Flujo guiado para productos descontinuados (*In-Modal Drill-Down*):** Permite marcar un producto como `Descontinuado`, evaluar impacto en cadena (`usedAsSubstituteForCount`), ajustar inventario y vincular su sucesor oficial sin abrir modales apilados.
3. **Gobernanza comercial de sustituciones:** Centraliza propuestas pendientes enviadas por asesores desde WhatsApp (`pending`), aprobaciones/rechazos, edición de reemplazo/relación/nota, activación/desactivación y eliminación definitiva de registros obsoletos.

### Inventario de Archivos del Módulo

| Capa | Archivo | Responsabilidad principal |
|---|---|---|
| **Ruta App Router** | `CRM/src/app/productos/page.tsx` | Punto de entrada `/productos` (renderiza `ProductsManagerWorkspace`). |
| **Workspace Principal** | `CRM/src/components/products/ProductsManagerWorkspace.tsx` | Pestañas (`Catálogo` / `Sustituciones de Productos`), KPIs, barra de filtros (Marca, Familia, Estado, Precio), tabla paginada (`40`/pág.) y eliminación. |
| **Wizard Producto UI** | `CRM/src/components/products/ProductMultiStepModal.tsx` | Modal nativo `<dialog>` en 3 pasos + **In-Modal Drill-Down** (`Shared Axis X Push / Pop`) para `Descontinuado`. |
| **Gobernanza Sustitutos UI** | `CRM/src/components/products/SubstitutionsTabWorkspace.tsx` | Pestaña 2: 4 KPIs accionables, tabla de relaciones, modales Crear/Editar, Rechazar, Historial y Eliminar definitivo. |
| **Tarjeta Selección UI** | `CRM/src/components/products/SelectedProductCard.tsx` | Componente compartido (*Input-to-Card Swap*) usado en los 3 selectores de sustitutos del CRM. |
| **Catálogo Estados** | `CRM/src/lib/product-status.ts` | Fuente única de verdad: `PRODUCT_STATUSES`, `PRODUCT_STATUS_OPTIONS`, `PRODUCT_STATUS_ALIASES`, normalización y metadata visual. |
| **Caché e Índices FTS** | `CRM/src/lib/products-cache.ts` | Caché de facetas en RAM (`TTL 10 min`, incluye `brands`, `categories`, `pricedCount`, `unpricedCount`, `statusCounts`) y sincronización FTS. |
| **Lógica Sustituciones** | `CRM/src/lib/substitutions.ts` | `recordSubstitutionEvent`, `syncOfficialCatalogSubstitute`, `resolveCatalogSubstituteTarget`, `syncSubstituteFromProductModal`. |
| **APIs Productos** | `CRM/src/app/api/products/route.ts` · `[code]/route.ts` · `[code]/substitutes/route.ts` | Búsqueda híbrida FTS5 + `Code COLLATE NOCASE`, filtro `?status=`, CRUD validado, cálculo `usedAsSubstituteForCount` y sustitutos por SKU. |
| **APIs Sustituciones** | `CRM/src/app/api/substitutions/route.ts` · `[id]/route.ts` · `[id]/history/route.ts` | Lista global, creación directa aprobada, edición de `substituteCode`/relación/nota, transiciones de estado, `DELETE` controlado e historial. |
| **Persistencia SQLite** | `CRM/src/lib/db.ts` · `AgentePower/DatabaseService.cs` | Migración idempotente de estados en `ProductsCatalog`, índice `idx_products_status`, tablas `ProductSubstitutes` y `ProductSubstituteEvents`. |

---

## 2. Arquitectura General, RBAC y Sincronización Bidireccional

```mermaid
flowchart LR
    UI["/productos (ProductsManagerWorkspace)"] <--> API_P["/api/products y /api/products/[code]"]
    UI <--> API_S["/api/substitutions y /api/products/[code]/substitutes"]
    API_P --> PS["src/lib/product-status.ts"]
    API_P --> PC["src/lib/products-cache.ts (TTL 10m + FTS)"]
    API_P --> SUB["src/lib/substitutions.ts"]
    API_S --> SUB
    PC <--> DB[("SQLite WAL: ProductsCatalog + Products_FTS + ProductSubstitutes")]
    SUB <--> DB
    BOT["AgentePower (.NET 8) RAG / Proformas"] <--> DB
```

### Principios de Acceso (RBAC) y Consistencia
- **Separación de roles:**
  - `sales_manager`: Acceso total a `/productos`, creación/edición/eliminación de SKUs, filtro por estado y gobernanza de sustituciones.
  - `advisor`: Acceso únicamente de lectura técnica y propuesta de sustitutos (`ApprovalStatus = 'pending'`) desde `ProductPickerModal` en `/`.
  - `admin`: Aislado estrictamente del área comercial (`HTTP 403` en rutas de catálogo y sustituciones).
- **Sincronización bidireccional `ProductsCatalog.SubstituteCode` <-> `ProductSubstitutes`:**
  - Desde **Paso 2 / Drill-Down** de `ProductMultiStepModal`, guardar un reemplazo (`POST /api/products` o `PATCH /api/products/[code]`) invoca `syncSubstituteFromProductModal`, manteniendo sincronizada la columna `ProductsCatalog.SubstituteCode` y el registro aprobado en `ProductSubstitutes`.
  - Desde la **pestaña Sustituciones** o desde `ProductPickerModal` (como gerente), aprobar o editar un sucesor `oficial` sincroniza automáticamente `ProductsCatalog.SubstituteCode` mediante `syncOfficialCatalogSubstitute` para que el Bot IA de `.NET 8` resuelva al sucesor actualizado en tiempo real.

---

## 3. Fuente Única de Verdad de Estados y Modelo de Gobernanza

### 3.1 Catálogo Maestro de Estados (`src/lib/product-status.ts`)

Todos los módulos del CRM consumen los **4 estados oficiales** sin listas duplicadas:

| Estado (`ProductStatus`) | Descripción (`hint`) | Variante `Badge` | Tono en selector del modal |
|---|---|---|---|
| `Disponible` | `Entrega inmediata / cotizable` | `success` | `border-emerald-200 bg-emerald-50/60 text-emerald-900` |
| `Bajo pedido` | `Importación o tiempo de entrega` | `human` | `border-amber-200 bg-amber-50/60 text-amber-900` |
| `Agotado` | `Sin inventario temporal` | `danger` | `border-rose-200 bg-rose-50/60 text-rose-900` |
| `Descontinuado` | `Configura sucesor y reemplazo` | `danger` | `border-slate-300 bg-slate-100/80 text-slate-900` |

**Normalización y migración de datos heredados (`db.ts` + `PRODUCT_STATUS_ALIASES`):**
- `Active` / `Activo` / `NULL` / vacío -> **`Disponible`** (`96` productos Sylvania legados unificados).
- `Bajo Pedido` (P mayúscula) -> **`Bajo pedido`** (`7,400` registros de importación unificados con `1` registro existente).
- **Distribución verificada en `ProductsCatalog` (`42,087` SKUs):**
  - `Disponible`: **`34,686`**
  - `Bajo pedido`: **`7,401`**
  - `Agotado`: **`0`**
  - `Descontinuado`: **`0`**
  - Valores fuera de catálogo (`Active`, `Bajo Pedido`, `NULL`): **`0`**

### 3.2 Ciclo de Vida y Gobernanza de `ProductSubstitutes`

```mermaid
stateDiagram-v2
    [*] --> pending : "Asesor propone desde Bandeja (/)"
    [*] --> approved : "Gerente crea en /productos o Bandeja"

    pending --> approved : "Aprobar (sincroniza si es oficial)"
    pending --> rejected : "Rechazar con motivo obligatorio"

    approved --> inactive : "Desactivar (PowerOff)"
    inactive --> approved : "Reactivar (RotateCcw)"

    inactive --> [*] : "Eliminar definitivo (DELETE)"
    rejected --> [*] : "Eliminar definitivo (DELETE)"
```

- **Regla de eliminación segura:** Las relaciones `approved` deben **desactivarse** primero (`inactive`) antes de poder eliminarse definitivamente (`DELETE /api/substitutions/[id]` rechaza con HTTP `400` cualquier intento sobre registros `approved` o `pending`).
- **Trazabilidad:** Cada creación, edición (incluido cambio de `SubstituteCode`), aprobación, rechazo, desactivación y reactivación registra un evento en `ProductSubstituteEvents` visible en el modal **Historial**.

---

## 4. Contratos de API y Flujos Secuenciales

### 4.1 Endpoints de Productos y Sustituciones

| Endpoint | Método | Propósito | Reglas y salidas clave |
|---|---|---|---|
| `/api/products` | `GET` | Consulta paginada y facetas | Soporta `search`, `brand`, `category`, `status` (los 4 estados oficiales sin importar stock; `400` si inválido), `priceMode`; retorna `products`, `totalCount`, `brands`, `categories`, `pricedCount`, `unpricedCount`, `statusCounts`. |
| `/api/products` | `POST` | Crea nuevo producto | Valida estado contra `normalizeProductStatus` (`400` si desconocido); sincroniza FTS, `invalidateProductFacetsCache()` y reemplazo oficial si aplica. |
| `/api/products/[code]` | `PATCH` / `DELETE` | Edita o elimina producto por Id/Code | `PATCH` valida estado (`400` si desconocido) o conserva `coerceProductStatus(current.Status)`; ejecuta `syncSubstituteFromProductModal` cuando hay reemplazo o estado `Descontinuado`. |
| `/api/products/[code]/substitutes` | `GET` / `POST` / `DELETE` | Sustitutos por SKU y conteo de impacto | `GET` devuelve `substitutes`, `pendingProposals` y `usedAsSubstituteForCount` (cuántos SKUs dependen de este producto como sustituto). |
| `/api/substitutions` | `GET` / `POST` | Lista global filtrada y creación directa | Filtros por `status`, `relationType`, `stockFilter` (`out_of_stock`), `search` y KPIs de resumen (`pendingCount`, `approvedCount`, `outOfStockApprovedCount`, `discontinuedWithoutSubCount`). |
| `/api/substitutions/[id]` | `PATCH` / `DELETE` | Edición, transición o borrado definitivo | `action: 'edit'` permite cambiar **`substituteCode`**, `relationType` y `technicalNote` (rechaza auto-sustitución y duplicados); `DELETE` solo procede en `inactive` o `rejected`. |
| `/api/substitutions/[id]/history` | `GET` | Auditoría cronológica de relación | Devuelve lista de eventos `ProductSubstituteEvents` ordenados por fecha descendente. |

### 4.2 Flujos Secuenciales Principales

#### A) Flujo de Producto `Descontinuado` con In-Modal Drill-Down

```mermaid
sequenceDiagram
    actor Gerente as "Gerente Comercial"
    participant Modal as "ProductMultiStepModal"
    participant API as "/api/products y /substitutes"
    participant DB as "SQLite WAL"

    Gerente->>Modal: "Abre edicion de producto (Paso 2)"
    Modal->>API: "GET /api/products/[code]/substitutes"
    API-->>Modal: "usedAsSubstituteForCount + sustituciones existentes"
    Gerente->>Modal: "Selecciona radio Descontinuado"
    Modal-->>Gerente: "Shared Axis X Push -> Vista Drill-Down (Escape regresa)"
    opt "usedAsSubstituteForCount > 0 o Stock > 0"
        Modal-->>Gerente: "Muestra alerta de impacto en cadena / boton Poner stock en 0"
    end
    Gerente->>Modal: "Busca sucesor FTS5 y elige candidato activo"
    Modal-->>Gerente: "Muestra SelectedProductCard (Marca, SKU, Stock/Unid., Familia, Nombre)"
    Gerente->>Modal: "Pulsa Aplicar configuracion -> Guardar producto"
    Modal->>API: "PATCH /api/products/[code] con status, substituteCode, relacion y nota"
    API->>DB: "Actualiza ProductsCatalog + syncSubstituteFromProductModal + FTS"
```

#### B) Gobernanza en Pestaña Sustituciones (Crear, Editar SKU Sustituto, Desactivar/Eliminar)

```mermaid
sequenceDiagram
    actor Asesor as "Asesor en /"
    actor Gerente as "Gerente en /productos"
    participant Tab as "SubstitutionsTabWorkspace"
    participant API as "/api/substitutions"

    Asesor->>API: "POST /api/products/[code]/substitutes (pending)"
    Gerente->>Tab: "Abre pestana Sustituciones (badge pendientes activo)"
    Tab->>API: "GET /api/substitutions?status=pending"
    Gerente->>Tab: "Pulsa Editar en fila -> cambia SubstituteCode con SelectedProductCard"
    Tab->>API: "PATCH /api/substitutions/[id] (action: edit)"
    Gerente->>Tab: "Pulsa Aprobar o Desactivar -> Eliminar definitivo (si inactive/rejected)"
    Tab->>API: "PATCH / DELETE /api/substitutions/[id]"
```

---

## 5. Especificación Completa de UI/UX

### 5.1 Sistema de Diseño y Patrones Visuales

- **Estética empresarial clara (`#FFFFFF` / `#F7F8FA`):** Superficies separadas por bordes de `1px` (`border-slate-200`), tipografía `Inter` para títulos/descripciones y `JetBrains Mono` (`font-mono tabular-nums`) en SKUs, precios USD, conteos de KPIs, stock y paginación.
- **Animación *Shared Axis X* (`src/app/globals.css`):** Clases `.pmk-axis-x-push` y `.pmk-axis-x-pop` (`220ms cubic-bezier(0.22, 1, 0.36, 1)`) para navegación intra-modal en el eje horizontal, desactivadas automáticamente cuando el usuario tiene `@media (prefers-reduced-motion: reduce)`.
- **Contenedor modal nativo:** `<dialog className="pmk-native-dialog">` con `showModal()`, soporte de cierre por clic fuera del área y `Escape` contextual (en drill-down regresa al Paso 2 en lugar de cerrar el modal completo).

### 5.2 Anatomía UI/UX de `ProductsManagerWorkspace` (`/productos`)

1. **Cabecera y Pestañas Accesibles (`role="tablist"`):**
   - Título operativo + botón primario **`Nuevo producto`** (solo visible en pestaña Catálogo).
   - Pestañas **`Catálogo`** y **`Sustituciones de Productos`** (con badge contador de propuestas pendientes) navegables por teclado con `ArrowLeft`, `ArrowRight`, `Home` y `End`.
2. **4 Tarjetas KPI del Catálogo (`bg-[#F7F8FA] rounded-xl`):**
   - `Total en catálogo` (`42,087`) · `Con precio asignado` (`14,841`, verde) · `Sin precio (0.00)` (`27,246`, ámbar) · `Marcas activas` (`32`).
3. **Barra de Búsqueda y Filtros Combinados:**
   - Buscador por código, nombre, marca o descripción (`280ms` debounce).
   - **`Filtrar por marca`** (`Todas las marcas` + 32 marcas).
   - **`Filtrar por familia`** (`Todas las familias` + hasta 120 familias).
   - **`Filtrar por estado`** (`Todos los estados` + los **4 estados oficiales** de `PRODUCT_STATUS_OPTIONS` con su conteo real en vivo desde `statusCounts`, independientemente del nivel de stock).
   - **`Filtrar por precio`** (`Todos los precios`, `Solo con precio`, `Sin precio`).
4. **Tabla del Catálogo (`40` filas por página):**
   - Columnas: `Código` (`font-mono`), `Marca`, `Producto` (+ serie), `Familia`, **`Estado`** (renderizado con `getProductStatusMeta(prod.Status)` para paridad total con el modal), `Precio USD`, `Stock` (`Stock + Unit`) y acciones (`Sustitutos` con resaltado azul cuando `SubstitutesCount > 0`, `Editar` y `Eliminar`).

### 5.3 Anatomía UI/UX de `ProductMultiStepModal` (Wizard 3 Pasos + Drill-Down)

- **Paso 1 — Identidad y Catálogo:** `code`, `brand`, `name`, `family`, `businessLine`, `series`.
- **Paso 2 — Comercial e Inventario:** `price`, `stock`, `unit`, y selector de **Estado de disponibilidad** en grid de 2 columnas iterando `PRODUCT_STATUS_OPTIONS` (`coerceProductStatus(product.Status)` asegura que todo producto legado quede marcado exactamente). Incluye resumen reactivo de reemplazo cuando `form.status === 'Descontinuado'` o ya tiene `substituteCode`, con botón directo para reabrir el drill-down.
- **In-Modal Drill-Down (`Producto descontinuado · Configurar reemplazo`):**
  - Botón **`Volver a Paso 2`** (`ArrowLeft`), alerta de impacto si `usedAsSubstituteForCount > 0`, aviso si `Stock > 0` con botón rápido **`Poner stock en 0`**, buscador FTS5 con *Input-to-Card Swap* (`SelectedProductCard`), selector de relación (`Sucesor oficial` por defecto) y nota técnica.
- **Paso 3 — Ficha Técnica y Confirmación:** `description`, `technicalSpecs`, `application` y resumen completo antes de guardar (mostrando `getProductStatusMeta(form.status).label` y código sustituto).

### 5.4 Anatomía UI/UX de `SubstitutionsTabWorkspace`

- **4 KPIs Accionables en un clic:**
  - `Pendientes por revisar` (`statusFilter = 'pending'`)
  - `Aprobadas activas` (`statusFilter = 'approved'`)
  - `Sustitutos sin stock` (`statusFilter = 'approved'`, `stockFilter = 'out_of_stock'`)
  - `Descontinuados sin sustituto` (informativo de brechas en catálogo)
- **Tabla de Gobernanza:** Comparativa lado a lado `Producto original` vs `Producto sustituto` (con `CompactStockPill`), tipo de relación, estado (`Pendiente`, `Aprobada`, `Rechazada`, `Inactiva`), autor/revisor y acciones según estado:
  - `pending`: `Aprobar`, `Rechazar` (con motivo obligatorio), `Editar`, `Historial`.
  - `approved`: `Desactivar` (`PowerOff`), `Editar` (permite cambiar también el SKU sustituto), `Historial`.
  - `inactive` / `rejected`: `Reactivar` (`RotateCcw`), `Editar`, `Historial` y **`Eliminar definitivo`** (`Trash2` con modal de confirmación).

### 5.5 Patrón Transversal *Input-to-Card Swap* (`SelectedProductCard.tsx`)

Unificado en los **3 selectores de sustitutos** del CRM (`ProductPickerModal`, drill-down de `ProductMultiStepModal` y modales Crear/Editar de `SubstitutionsTabWorkspace`):
- Al elegir un candidato en el autocompletado FTS5, el `<input>` desaparece y se renderiza **`<SelectedProductCard />`**, mostrando:
  - Icono de confirmación `CheckCircle2` (o estilo neutro `variant="readonly"` para el producto original fijo al editar).
  - **Marca**, **SKU** en pill `font-mono tabular-nums`, **`<ProductStockStatusPill />`** (stock exacto + unidad de medida o `Sin stock · Unid.` / `Descontinuado`), **Familia/Categoría** y **Nombre comercial** completo (sin exponer precios).
  - Botón **`Cambiar`** en esquina superior derecha que limpia la selección y devuelve el foco automáticamente al `<input>` de búsqueda.
  - Micro-avisos contextuales si el producto seleccionado está sin stock o marcado como descontinuado.
  - Bloqueo de candidatos con estado `Descontinuado` dentro de los desplegables de sustitutos y validación que exige selección confirmada antes de guardar o enviar.

---

## 6. Matriz de Validaciones, Edge Cases y Comportamiento del Sistema

| Escenario / Edge Case | Comportamiento exacto implementado |
|---|---|
| **Producto importado históricamente con `Status = 'Bajo Pedido'` o `'Active'`** | `db.ts` normaliza en SQLite a `'Bajo pedido'` y `'Disponible'`; además `coerceProductStatus` y `getProductStatusMeta` aseguran mapeo consistente en tabla, filtro y modal. |
| **Solicitud `GET/POST/PATCH` a `/api/products` con estado desconocido** | La API responde **HTTP `400`** con `invalidProductStatusMessage()` indicando los 4 valores oficiales en lugar de aceptar o sustituir silenciosamente valores inválidos. |
| **Filtro por estado seleccionado (`Disponible`, `Bajo pedido`, `Agotado`, `Descontinuado`)** | Filtra directamente sobre `ProductsCatalog.Status` normalizado, sin importar si `Stock` es `0` o `> 0`, y refleja los totales globales en `statusCounts`. |
| **Gerente edita producto usado como sustituto por otros SKUs (`usedAsSubstituteForCount > 0`) y lo marca `Descontinuado`** | El drill-down muestra banner de impacto en cadena advirtiendo cuántos productos dependen de él para revisión en *Sustituciones de Productos*. |
| **Gerente intenta eliminar (`DELETE`) una sustitución en estado `approved`** | El backend bloquea con **HTTP `400`**; solo se habilita `Eliminar definitivo` en la UI cuando la relación está `inactive` o `rejected`. |
| **Usuario edita sustitución y pulsa `Cambiar` en `SelectedProductCard`** | Limpia la selección previa y retorna foco al buscador FTS5 sin re-hidratar el código anterior automáticamente ni permitir guardar hasta elegir un nuevo candidato válido. |
