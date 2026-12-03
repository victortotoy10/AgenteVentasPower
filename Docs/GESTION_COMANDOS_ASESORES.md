# Gobernanza de Comandos Rápidos para Asesores — Power ElectriMK

> Manual operativo oficial para la gestión comercial desde WhatsApp ([AdvisorCommandService.cs](file:///c:/Users/lenovo/Desktop/AgenteVentasPower/AgentePower/Services/AdvisorCommandService.cs)) y su sincronización con el `CRM`.

---

## 1. Roles, Autorización y Alcance

### Roles autorizados (`Advisors` en SQLite)
| Rol | Origen / Configuración | Tope de descuento (`/aprobar`) | Cola de atención |
| :--- | :--- | :---: | :--- |
| **`advisor` (Asesor Comercial)** | Sembrado por defecto desde `ADVISOR_WHATSAPP_NUMBER` y `ADDITIONAL_ADVISOR_NUMBERS` o tabla `Advisors`. | **20%** (`ADVISOR_MAX_DISCOUNT_PCT=20`) | **Cola compartida** (cualquier asesor autorizado puede atender cualquier lead pendiente). |
| **`supervisor` (Supervisor / Gerencia)** | Números en `SUPERVISOR_WHATSAPP_NUMBERS` o `Role = 'supervisor'` en tabla `Advisors`. | **50%** (`SUPERVISOR_MAX_DISCOUNT_PCT=50`) | Acceso total a toda la cola compartida y descuentos especiales. |

* **Seguridad de entrada:** Ningún número de cliente externo puede ejecutar comandos `/`. Todo mensaje que comience con `/` desde un teléfono que no figure activo en `Advisors` se procesa como mensaje normal de cliente.
* **Anti-duplicado:** Los comandos de acción tienen deduplicación en memoria de **8 segundos** por `(AdvisorPhone, Comando)` para evitar aprobaciones o cierres dobles por reenvío accidental.
* **Auditoría completa (`CommandAuditLog`):** Cada comando recibido registra `AdvisorPhone`, `AdvisorName`, `AdvisorRole`, `Command`, `RawText`, `TargetCustomer`, `QuoteNumber`, `Success` y `ResultSummary`.

---

## 2. Alcance Operativo: WhatsApp vs CRM

| Canal | Operaciones permitidas |
| :--- | :--- |
| **Comandos WhatsApp** *(gestión rápida en calle/bodega)* | Consultar `/pendientes`, `/proformas`, `/ver`, `/historial`; aprobar/rechazar borradores dentro del tope del rol; responder (`/r`), guardar nota interna (`/nota`), pausar/reactivar IA (`/pausar`, `/bot`); cerrar oportunidades (`/ganada`, `/perdida`). |
| **Exclusivo del CRM web** *(operaciones sensibles o edición profunda)* | Crear proformas desde cero o editar ítems/precios unitarios y **reemitir nuevas versiones** (`ParentQuoteId`, `superseded`); autorizar descuentos superiores al tope o condiciones de crédito; reabrir ventas ya cerradas (`won`/`lost`); ver métricas globales (`/analytics`) y tablero Kanban (`/pipeline`). |

---

## 3. Catálogo de Comandos, Restricciones y Límites

### A. Consulta y Diagnóstico
| Comando | Sintaxis | Función y restricciones |
| :--- | :--- | :--- |
| **`/ayuda`** *(alias `/menu`, `/help`)* | `/ayuda` | Muestra perfil del asesor activo, rol, tope de descuento y lista completa de comandos. |
| **`/pendientes`** | `/pendientes` | Lista hasta 10 clientes en espera o modo humano con estado (`IA recopilando` / `HUMANO ACTIVO`) e indicador de ventana Meta 24h (`🟢 <24h` vs `⚠️ >24h`). |
| **`/proformas`** | `/proformas` | Expira automáticamente vencidas y muestra **2 bloques:** **(1)** *Borradores por aprobar* (`pending_approval`) con ventana 24h y **(2)** *Enviadas vigentes en negociación* (`sent`) con fecha de vencimiento. |
| **`/ver`** | `/ver <num_proforma>` | Muestra ficha técnica de la proforma: estado, versión, vigencia, ventana 24h, cliente/RUC/ciudad, desglose de ítems, subtotal, descuento, IVA 15%, total y atajos disponibles. |
| **`/historial`** | `/historial <número>` | Últimos 10 mensajes del cliente + etapa actual + notas internas recientes + ventana 24h. |

### B. Aprobación y Cierre de Proformas
| Comando | Sintaxis | Límites y validaciones obligatorias |
| :--- | :--- | :--- |
| **`/aprobar`** | `/aprobar <num> [desc %]` | Recalcula totales en C#, genera PDF oficial, lo envía al cliente y pausa la IA (`BotActive=0`). **Restricciones:** bloqueado si la proforma ya expiró; descuento limitado estrictamente a **`20%` (Asesor)** o **`50%` (Supervisor)**. |
| **`/rechazar`** | `/rechazar <num> [motivo]` | Descarta borrador `pending_approval` sin enviarlo al cliente y guarda `LostReason` opcional para trazabilidad. |
| **`/ganada`** *(alias `/won`)* | `/ganada <num_o_proforma> [monto] [confirmar]` | Cierra oportunidad como `won` sincronizando `Quotations` y `Contacts`. **Restricciones:** si el cliente tiene 2+ proformas abiertas exige el `#QuoteNumber`; si la proforma está `expired`, exige confirmación explícita con la palabra `confirmar` (`/ganada <num> confirmar`). |
| **`/perdida`** *(alias `/lost`)* | `/perdida <num_o_proforma> <motivo>` | Cierra como `lost` guardando el motivo en BD. **Restricción obligatoria:** rechaza el cierre si no se especifica un motivo válido (mín. 3 caracteres, ej. `Precio`, `Stock`, `Sin respuesta`). |

### C. Control de Chat y Relevo IA
| Comando | Sintaxis | Función y restricciones |
| :--- | :--- | :--- |
| **`/r`** *(alias `/responder`)* | `/r <num> <mensaje>` | Envía el texto desde el WhatsApp oficial al cliente, pausa la IA (`BotActive=0`) y mueve `Stage = negotiation`. Sujeto a ventana Meta 24h (`⚠️ >24h`). |
| **`/nota`** | `/nota <num> <texto>` | Anexa nota interna con fecha/hora Ecuador y firma del asesor en `ConversationSettings.InternalNotes`, visible en el CRM e inyectada en `<contexto_crm>` al reactivar la IA. |
| **`/pausar`** | `/pausar <num>` | Silencia la IA (`BotActive=0`) dejando el chat en modo humano. |
| **`/bot`** *(alias `/activar`)* | `/bot <num> [retomar]` | Reactiva la IA; con `retomar` fuerza un mensaje breve de seguimiento citando la proforma activa (`#...`). |
