PRAGMA foreign_keys = ON;
BEGIN TRANSACTION;

UPDATE ProductsCatalog
SET Code = 'PEMK-' || UPPER(TRIM(Code))
WHERE TRIM(COALESCE(Code, '')) != ''
  AND UPPER(TRIM(Code)) NOT LIKE 'PEMK-%';

UPDATE ProductsCatalog
SET SubstituteCode = 'PEMK-' || UPPER(TRIM(SubstituteCode))
WHERE TRIM(COALESCE(SubstituteCode, '')) != ''
  AND UPPER(TRIM(SubstituteCode)) NOT LIKE 'PEMK-%';

UPDATE ProductSubstitutes
SET ProductCode = 'PEMK-' || UPPER(TRIM(ProductCode))
WHERE TRIM(COALESCE(ProductCode, '')) != ''
  AND UPPER(TRIM(ProductCode)) NOT LIKE 'PEMK-%';

UPDATE ProductSubstitutes
SET SubstituteCode = 'PEMK-' || UPPER(TRIM(SubstituteCode))
WHERE TRIM(COALESCE(SubstituteCode, '')) != ''
  AND UPPER(TRIM(SubstituteCode)) NOT LIKE 'PEMK-%';

UPDATE ProductSubstituteEvents
SET ProductCode = 'PEMK-' || UPPER(TRIM(ProductCode))
WHERE TRIM(COALESCE(ProductCode, '')) != ''
  AND UPPER(TRIM(ProductCode)) NOT LIKE 'PEMK-%';

UPDATE ProductSubstituteEvents
SET SubstituteCode = 'PEMK-' || UPPER(TRIM(SubstituteCode))
WHERE TRIM(COALESCE(SubstituteCode, '')) != ''
  AND UPPER(TRIM(SubstituteCode)) NOT LIKE 'PEMK-%';

UPDATE ProductSearchAnalytics
SET ProductCode = 'PEMK-' || UPPER(TRIM(ProductCode))
WHERE TRIM(COALESCE(ProductCode, '')) != ''
  AND UPPER(TRIM(ProductCode)) NOT LIKE 'PEMK-%';

INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');

COMMIT;
