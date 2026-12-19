-- Capa 1: Migración idempotente de Proformas al modelo de 3 estados documentales
-- ('pendiente', 'aprobado', 'anulado') + tabla inmutable QuotationStatusHistory.
-- Regla de seguridad: NO sobrescribe registros con Status IN ('won', 'lost') porque
-- CRM/src/app/api/stats/route.ts y CRM/src/app/api/pipeline/route.ts aún los consultan.

PRAGMA foreign_keys = ON;
PRAGMA busy_timeout = 5000;

BEGIN TRANSACTION;

-- 1. Tabla inmutable de historial de estados de proformas
CREATE TABLE IF NOT EXISTS QuotationStatusHistory (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    QuotationId INTEGER NOT NULL REFERENCES Quotations(Id) ON DELETE CASCADE,
    FromStatus TEXT NULL,
    ToStatus TEXT NOT NULL CHECK (ToStatus IN ('pendiente', 'aprobado', 'anulado')),
    ActorType TEXT NOT NULL CHECK (ActorType IN ('ia', 'advisor', 'sales_manager', 'system')),
    ActorName TEXT NOT NULL,
    ReasonCode TEXT NULL CHECK (
        ReasonCode IS NULL OR ReasonCode IN (
            'expired',
            'superseded',
            'client_not_interested',
            'client_new_quote',
            'pending_abandoned',
            'advisor_cancelled'
        )
    ),
    ReasonNote TEXT NULL,
    CreatedAt DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 2. Índices requeridos (idempotentes)
CREATE INDEX IF NOT EXISTS idx_qsh_quote_date
    ON QuotationStatusHistory (QuotationId, CreatedAt DESC);

CREATE INDEX IF NOT EXISTS idx_quotations_status_advisor
    ON Quotations (Status, AdvisorName);

CREATE INDEX IF NOT EXISTS idx_quotations_parent
    ON Quotations (ParentQuoteId);

CREATE INDEX IF NOT EXISTS idx_quotations_created_status
    ON Quotations (CreatedAt DESC, Status, AdvisorName);

-- 3. Backfill idempotente de QuotationStatusHistory (excluye 'won' y 'lost')
INSERT INTO QuotationStatusHistory (
    QuotationId,
    FromStatus,
    ToStatus,
    ActorType,
    ActorName,
    ReasonCode,
    ReasonNote,
    CreatedAt
)
SELECT
    q.Id,
    NULL AS FromStatus,
    CASE LOWER(COALESCE(q.Status, 'draft'))
        WHEN 'draft' THEN 'pendiente'
        WHEN 'pending_approval' THEN 'pendiente'
        WHEN 'pendiente' THEN 'pendiente'
        WHEN 'sent' THEN 'aprobado'
        WHEN 'approved' THEN 'aprobado'
        WHEN 'aprobado' THEN 'aprobado'
        WHEN 'rejected' THEN 'anulado'
        WHEN 'expired' THEN 'anulado'
        WHEN 'superseded' THEN 'anulado'
        WHEN 'anulado' THEN 'anulado'
    END AS ToStatus,
    CASE
        WHEN LOWER(COALESCE(q.Status, '')) = 'expired' THEN 'system'
        WHEN LOWER(COALESCE(q.Status, 'draft')) IN ('draft', 'pending_approval', 'pendiente')
             AND (
                 LOWER(COALESCE(q.Origin, '')) = 'sistema'
                 OR COALESCE(q.AdvisorName, '') LIKE '%Borrador IA%'
                 OR COALESCE(q.AdvisorName, '') LIKE '%AgentePower%'
                 OR COALESCE(q.AdvisorName, '') LIKE '%Bot IA%'
             )
            THEN 'ia'
        ELSE 'advisor'
    END AS ActorType,
    CASE
        WHEN LOWER(COALESCE(q.Status, '')) = 'expired' THEN 'Sistema automático'
        WHEN LOWER(COALESCE(q.Status, 'draft')) IN ('draft', 'pending_approval', 'pendiente')
             AND (
                 LOWER(COALESCE(q.Origin, '')) = 'sistema'
                 OR COALESCE(q.AdvisorName, '') LIKE '%Borrador IA%'
                 OR COALESCE(q.AdvisorName, '') LIKE '%AgentePower%'
                 OR COALESCE(q.AdvisorName, '') LIKE '%Bot IA%'
             )
            THEN 'AgentePower IA'
        ELSE COALESCE(
            NULLIF(
                TRIM(
                    REPLACE(
                        REPLACE(
                            REPLACE(COALESCE(q.AdvisorName, ''), '(Borrador IA)', ''),
                            'Borrador IA',
                            ''
                        ),
                        '(Bot IA)',
                        ''
                    )
                ),
                ''
            ),
            'Asesor comercial'
        )
    END AS ActorName,
    CASE LOWER(COALESCE(q.Status, ''))
        WHEN 'rejected' THEN 'advisor_cancelled'
        WHEN 'expired' THEN 'expired'
        WHEN 'superseded' THEN 'superseded'
        ELSE NULL
    END AS ReasonCode,
    CASE
        WHEN LOWER(COALESCE(q.Status, '')) = 'superseded' THEN (
            SELECT c.QuoteNumber
            FROM Quotations c
            WHERE c.ParentQuoteId = q.Id
            ORDER BY c.Id DESC
            LIMIT 1
        )
        ELSE NULLIF(TRIM(q.LostReason), '')
    END AS ReasonNote,
    COALESCE(q.ClosedAt, q.CreatedAt, CURRENT_TIMESTAMP) AS CreatedAt
FROM Quotations q
WHERE LOWER(COALESCE(q.Status, 'draft')) IN (
        'draft',
        'pending_approval',
        'sent',
        'approved',
        'rejected',
        'expired',
        'superseded',
        'pendiente',
        'aprobado',
        'anulado'
    )
  AND NOT EXISTS (
        SELECT 1
        FROM QuotationStatusHistory h
        WHERE h.QuotationId = q.Id
    );

-- 4. Normalizar Quotations.Status (preservando intactos 'won' y 'lost')
UPDATE Quotations
SET Status = CASE LOWER(COALESCE(Status, 'draft'))
        WHEN 'draft' THEN 'pendiente'
        WHEN 'pending_approval' THEN 'pendiente'
        WHEN 'sent' THEN 'aprobado'
        WHEN 'approved' THEN 'aprobado'
        WHEN 'rejected' THEN 'anulado'
        WHEN 'expired' THEN 'anulado'
        WHEN 'superseded' THEN 'anulado'
        ELSE Status
    END
WHERE LOWER(COALESCE(Status, 'draft')) IN (
    'draft',
    'pending_approval',
    'sent',
    'approved',
    'rejected',
    'expired',
    'superseded'
);

-- 5. Normalizar AdvisorName = NULL en proformas pendientes creadas por IA sin asesor asignado real
UPDATE Quotations
SET AdvisorName = NULL
WHERE Status = 'pendiente'
  AND (
      LOWER(COALESCE(Origin, '')) = 'sistema'
      OR COALESCE(AdvisorName, '') LIKE '%Borrador IA%'
      OR COALESCE(AdvisorName, '') LIKE '%AgentePower%'
      OR COALESCE(AdvisorName, '') LIKE '%Bot IA%'
  )
  AND (
      AdvisorName IS NULL
      OR TRIM(AdvisorName) = ''
      OR AdvisorName LIKE '%Borrador IA%'
      OR AdvisorName LIKE '%AgentePower%'
      OR AdvisorName LIKE '%Bot IA%'
  );

COMMIT;
