PRAGMA foreign_keys = ON;
BEGIN TRANSACTION;

-- 1. Limpiar '(Borrador IA)' y valores vacíos en AdvisorName en cualquier estado
UPDATE Quotations
SET AdvisorName = NULL
WHERE AdvisorName LIKE '%(Borrador IA)%'
   OR TRIM(COALESCE(AdvisorName, '')) = '';

-- 2. Reparar ReasonNote en eventos 'superseded' migrados usando el QuoteNumber sucesor real
UPDATE QuotationStatusHistory
SET ReasonNote = (
    SELECT c.QuoteNumber
    FROM Quotations c
    WHERE c.ParentQuoteId = QuotationStatusHistory.QuotationId
    ORDER BY c.Id DESC
    LIMIT 1
)
WHERE ReasonCode = 'superseded'
  AND (ReasonNote IS NULL OR ReasonNote NOT GLOB '[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]*')
  AND EXISTS (
      SELECT 1 FROM Quotations c WHERE c.ParentQuoteId = QuotationStatusHistory.QuotationId
  );

COMMIT;
