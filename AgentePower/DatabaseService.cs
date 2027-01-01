using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentePower;

public record ChatRecord(string Role, string Message, string? MediaUrl = null, string? MediaType = null);

public record QuotationRecord(
    int Id,
    string QuoteNumber,
    string CustomerNumber,
    string CustomerName,
    string Status,
    string ItemsJson,
    double Subtotal,
    double Discount,
    double IvaAmount,
    double TotalAmount,
    string PaymentTerms,
    string DeliveryNote,
    string? AdvisorName,
    string ClientRuc,
    string ClientCity,
    string ClientAddress,
    string CreatedAt,
    int ValidityDays = 7,
    string ValidUntil = "",
    int? ParentQuoteId = null,
    int Version = 1,
    string Origin = "asesor",
    double IvaRate = 15.0,
    string UpdatedAt = "",
    string SessionId = "",
    string? SaleOutcome = null
);

public record QuotationStatusHistoryRecord(
    int Id,
    int QuotationId,
    string? FromStatus,
    string ToStatus,
    string ActorType,
    string ActorName,
    string? ReasonCode,
    string? ReasonNote,
    string CreatedAt
);

public record QuotationCancelStoreResult(
    bool Success,
    int StatusCode,
    string Message,
    string? CustomerNumber = null,
    string? PreviousStatus = null
);

public record ConversationState(
    string CustomerNumber,
    bool BotActive,
    string Priority,
    string Stage,
    string Name,
    string? InternalNotes,
    string? HandoffReason,
    DateTime? LastNotifiedAt,
    double DealValue = 0.0,
    string? LostReason = null,
    DateTime? LastMessageAt = null,
    DateTime? SettingsUpdatedAt = null,
    string AssignedAdvisor = "",
    string ClientRuc = "",
    string ClientCity = "",
    string ActiveSessionId = "",
    DateTime? ContextResetAt = null,
    long ContextResetAfterMessageId = 0,
    int? AssignedAdvisorId = null,
    DateTime? LastAgentMessageAt = null
);

public record PendingLeadInfo(
    string CustomerNumber,
    string Name,
    string Stage,
    string Priority,
    bool BotActive,
    int UnreadCount,
    string LastMessage,
    string LastMessageAt,
    string AssignedAdvisor = ""
);

public record AdvisorProfile(
    string PhoneNumber,
    string Name,
    string Role,
    double MaxDiscountPercent,
    bool IsActive
);

/// <summary>
/// Entidad de producto técnico industrial optimizada para Compras y Técnicos (Sin precios).
/// </summary>
public record ProductRecord(
    string Brand,
    string BusinessLine,
    string Family,
    string Series,
    string Code,
    string Name,
    string Description,
    string TechnicalSpecs,
    string Application,
    string Status = "Disponible",
    int SearchCount = 0,
    double Price = 0.0,
    int Stock = 0,
    string Unit = "Unid.",
    string SubstituteCode = "",
    string PriceUpdatedAt = ""
)
{
    // Propiedad de compatibilidad con código previo si es requerida
    public string Category => Family;
}

public class DatabaseService : ICatalogStore, IConversationStore, IQuotationStore, IAdvisorStore
{
    private readonly string _connectionString;

    public DatabaseService(string? dbPath = null)
    {
        var envPath = Environment.GetEnvironmentVariable("DATABASE_PATH");
        var path = !string.IsNullOrWhiteSpace(dbPath)
            ? dbPath
            : (!string.IsNullOrWhiteSpace(envPath)
                ? envPath
                : Path.Combine(AppContext.BaseDirectory, "agente_ventas.db"));
        _connectionString = $"Data Source={path};";
        InitDatabase();
    }

    public string ConnectionString => _connectionString;

    private void InitDatabase()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        // 1. Pragmas de alto rendimiento (Análogo a Buffer Pool y configuración OLTP)
        using var pragmaCmd = connection.CreateCommand();
        pragmaCmd.CommandText = """
            PRAGMA journal_mode = WAL;          -- Concurrencia alta de lectura y escritura
            PRAGMA synchronous = NORMAL;        -- Minimiza esperas de I/O a disco
            PRAGMA busy_timeout = 5000;         -- Espera ante contención compartida con CRM
            PRAGMA foreign_keys = ON;           -- Integridad referencial en QuotationStatusHistory
            PRAGMA cache_size = -16000;         -- 16 MB de caché en RAM (O2: < 250 MB total)
            PRAGMA temp_store = MEMORY;         -- Almacenamiento temporal en RAM
        """;
        pragmaCmd.ExecuteNonQuery();

        // 2. Tabla de historial de chat para memoria conversacional
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ChatHistory (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CustomerNumber TEXT NOT NULL,
                Role TEXT NOT NULL, -- 'user', 'model' o 'agent'
                Message TEXT NOT NULL,
                MediaUrl TEXT,
                MediaType TEXT,
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );
            CREATE INDEX IF NOT EXISTS idx_chat_customer ON ChatHistory (CustomerNumber, CreatedAt DESC);

            -- 3. Tabla relacional de Catálogo Técnico
            CREATE TABLE IF NOT EXISTS ProductsCatalog (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Brand TEXT NOT NULL,
                BusinessLine TEXT NOT NULL,
                Family TEXT NOT NULL,
                Series TEXT,
                Code TEXT NOT NULL UNIQUE,
                Name TEXT NOT NULL,
                Description TEXT,
                TechnicalSpecs TEXT,
                Application TEXT,
                Status TEXT DEFAULT 'Disponible',
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );

            CREATE INDEX IF NOT EXISTS idx_products_brand ON ProductsCatalog (Brand);
            CREATE INDEX IF NOT EXISTS idx_products_line ON ProductsCatalog (BusinessLine);
            CREATE INDEX IF NOT EXISTS idx_products_family ON ProductsCatalog (Family);
            CREATE INDEX IF NOT EXISTS idx_products_series ON ProductsCatalog (Series);
            CREATE INDEX IF NOT EXISTS idx_products_code ON ProductsCatalog (Code);
            CREATE INDEX IF NOT EXISTS idx_products_code_nocase ON ProductsCatalog (Code COLLATE NOCASE);

            -- 4. Tabla Virtual FTS5 (Full-Text Search) con BM25 para Técnicos
            CREATE VIRTUAL TABLE IF NOT EXISTS Products_FTS USING fts5(
                Code,
                Name,
                Brand,
                BusinessLine,
                Family,
                Series,
                Description,
                TechnicalSpecs,
                Application,
                content='ProductsCatalog',
                content_rowid='Id'
            );

            -- Triggers para mantener sincronizado el índice FTS5 automáticamente
            CREATE TRIGGER IF NOT EXISTS trg_products_insert AFTER INSERT ON ProductsCatalog BEGIN
                INSERT INTO Products_FTS (rowid, Code, Name, Brand, BusinessLine, Family, Series, Description, TechnicalSpecs, Application)
                VALUES (new.Id, new.Code, new.Name, new.Brand, new.BusinessLine, new.Family, new.Series, new.Description, new.TechnicalSpecs, new.Application);
            END;

            CREATE TRIGGER IF NOT EXISTS trg_products_delete AFTER DELETE ON ProductsCatalog BEGIN
                INSERT INTO Products_FTS (Products_FTS, rowid, Code, Name, Brand, BusinessLine, Family, Series, Description, TechnicalSpecs, Application)
                VALUES ('delete', old.Id, old.Code, old.Name, old.Brand, old.BusinessLine, old.Family, old.Series, old.Description, old.TechnicalSpecs, old.Application);
            END;

            DROP TRIGGER IF EXISTS trg_products_update;
            CREATE TRIGGER trg_products_update AFTER UPDATE OF Code, Name, Brand, BusinessLine, Family, Series, Description, TechnicalSpecs, Application ON ProductsCatalog BEGIN
                INSERT INTO Products_FTS (Products_FTS, rowid, Code, Name, Brand, BusinessLine, Family, Series, Description, TechnicalSpecs, Application)
                VALUES ('delete', old.Id, old.Code, old.Name, old.Brand, old.BusinessLine, old.Family, old.Series, old.Description, old.TechnicalSpecs, old.Application);
                INSERT INTO Products_FTS (rowid, Code, Name, Brand, BusinessLine, Family, Series, Description, TechnicalSpecs, Application)
                VALUES (new.Id, new.Code, new.Name, new.Brand, new.BusinessLine, new.Family, new.Series, new.Description, new.TechnicalSpecs, new.Application);
            END;
        """;
        cmd.ExecuteNonQuery();

        // 4b. Esquema de Telemetría de Demanda para el Agente Comercial
        try
        {
            using var alterCmd1 = connection.CreateCommand();
            alterCmd1.CommandText = "ALTER TABLE ProductsCatalog ADD COLUMN SearchCount INTEGER DEFAULT 0;";
            alterCmd1.ExecuteNonQuery();
        }
        catch { }

        try
        {
            using var alterCmd2 = connection.CreateCommand();
            alterCmd2.CommandText = "ALTER TABLE ProductsCatalog ADD COLUMN LastQueriedAt DATETIME;";
            alterCmd2.ExecuteNonQuery();
        }
        catch { }

        using var analyticsCmd = connection.CreateCommand();
        analyticsCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ProductSearchAnalytics (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ProductCode TEXT NOT NULL,
                Brand TEXT NOT NULL,
                Family TEXT NOT NULL,
                Series TEXT,
                QueryTerm TEXT NOT NULL,
                CustomerNumber TEXT,
                CustomerUuid TEXT,
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );
            CREATE INDEX IF NOT EXISTS idx_analytics_code ON ProductSearchAnalytics (ProductCode);
            CREATE INDEX IF NOT EXISTS idx_analytics_family ON ProductSearchAnalytics (Family);
            CREATE INDEX IF NOT EXISTS idx_analytics_brand ON ProductSearchAnalytics (Brand);
            CREATE INDEX IF NOT EXISTS idx_analytics_created ON ProductSearchAnalytics (CreatedAt);
        """;
        analyticsCmd.ExecuteNonQuery();

        // 4c. Tablas compatibles con Power ElectriMK CRM (Traspaso a Humano + Idempotencia wamid)
        using var handoffSchemaCmd = connection.CreateCommand();
        handoffSchemaCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Contacts (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CustomerNumber TEXT UNIQUE NOT NULL,
                Name TEXT NOT NULL,
                Company TEXT,
                Channel TEXT DEFAULT 'whatsapp',
                Stage TEXT DEFAULT 'lead',
                AssignedAdvisor TEXT DEFAULT '',
                AssignedAdvisorId INTEGER,
                AssignedAt DATETIME,
                AssignedByUserId INTEGER,
                DealValue REAL DEFAULT 0.0,
                UnreadCount INTEGER DEFAULT 0,
                LastMessage TEXT,
                LastMessageAt DATETIME DEFAULT CURRENT_TIMESTAMP,
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );
            CREATE INDEX IF NOT EXISTS idx_contacts_lastmsg ON Contacts (LastMessageAt DESC);

            CREATE TABLE IF NOT EXISTS ConversationSettings (
                CustomerNumber TEXT PRIMARY KEY,
                BotActive INTEGER DEFAULT 1,
                Priority TEXT DEFAULT 'normal',
                InternalNotes TEXT,
                HandoffReason TEXT,
                LastNotifiedAt DATETIME,
                InactivityNudgeSent INTEGER DEFAULT 0,
                UpdatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS ProcessedWebhookMessages (
                MessageId TEXT PRIMARY KEY,
                CustomerNumber TEXT,
                ProcessedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );
        """;
        handoffSchemaCmd.ExecuteNonQuery();

        foreach (var alterSql in new[]
        {
            "ALTER TABLE ProductsCatalog ADD COLUMN Price REAL DEFAULT 0.0;",
            "ALTER TABLE ProductsCatalog ADD COLUMN Stock INTEGER DEFAULT 0;",
            "ALTER TABLE ProductsCatalog ADD COLUMN Unit TEXT DEFAULT 'Unid.';",
            "ALTER TABLE ConversationSettings ADD COLUMN HandoffReason TEXT;",
            "ALTER TABLE ConversationSettings ADD COLUMN LastNotifiedAt DATETIME;",
            "ALTER TABLE ConversationSettings ADD COLUMN InactivityNudgeSent INTEGER DEFAULT 0;",
            "ALTER TABLE ChatHistory ADD COLUMN MediaUrl TEXT;",
            "ALTER TABLE ChatHistory ADD COLUMN MediaType TEXT;",
            "ALTER TABLE ProductsCatalog ADD COLUMN SubstituteCode TEXT;",
            "ALTER TABLE ProductsCatalog ADD COLUMN PriceUpdatedAt DATETIME;",
            "ALTER TABLE ProductSearchAnalytics ADD COLUMN CustomerUuid TEXT;",
            "ALTER TABLE Contacts ADD COLUMN LostReason TEXT;",
            "ALTER TABLE Contacts ADD COLUMN ClosedAt DATETIME;",
            "ALTER TABLE Contacts ADD COLUMN AssignedAdvisorId INTEGER;",
            "ALTER TABLE Contacts ADD COLUMN AssignedAt DATETIME;",
            "ALTER TABLE Contacts ADD COLUMN AssignedByUserId INTEGER;",
            "ALTER TABLE ConversationSettings ADD COLUMN ActiveSessionId TEXT DEFAULT '';",
            "ALTER TABLE ConversationSettings ADD COLUMN ContextResetAt DATETIME;",
            "ALTER TABLE ConversationSettings ADD COLUMN ContextResetAfterMessageId INTEGER DEFAULT 0;"
        })
        {
            try
            {
                using var alterHandoff = connection.CreateCommand();
                alterHandoff.CommandText = alterSql;
                alterHandoff.ExecuteNonQuery();
            }
            catch { }
        }

        // Tablas de historial de asignación y notificaciones in-app CRM (RBAC Gerente / Asesor)
        try
        {
            using var rbacSchemaCmd = connection.CreateCommand();
            rbacSchemaCmd.CommandText = """
                CREATE INDEX IF NOT EXISTS idx_contacts_assigned_advisor_id ON Contacts (AssignedAdvisorId);

                CREATE TABLE IF NOT EXISTS ContactAssignmentHistory (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    ContactId INTEGER,
                    CustomerNumber TEXT NOT NULL,
                    FromAdvisorId INTEGER,
                    FromAdvisorName TEXT DEFAULT '',
                    ToAdvisorId INTEGER,
                    ToAdvisorName TEXT DEFAULT '',
                    ChangedByUserId INTEGER,
                    ChangedByName TEXT DEFAULT '',
                    Reason TEXT DEFAULT '',
                    CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
                );
                CREATE INDEX IF NOT EXISTS idx_contact_assignment_history_num ON ContactAssignmentHistory (CustomerNumber, CreatedAt DESC);

                CREATE TABLE IF NOT EXISTS CrmNotifications (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RecipientUserId INTEGER NOT NULL,
                    Type TEXT NOT NULL,
                    CustomerNumber TEXT DEFAULT '',
                    Title TEXT NOT NULL,
                    Body TEXT NOT NULL,
                    PayloadJson TEXT DEFAULT '{}',
                    IsRead INTEGER NOT NULL DEFAULT 0,
                    CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP,
                    ReadAt DATETIME
                );
                CREATE INDEX IF NOT EXISTS idx_crm_notifications_recipient ON CrmNotifications (RecipientUserId, IsRead, CreatedAt DESC);
            """;
            rbacSchemaCmd.ExecuteNonQuery();

            // Backfill idempotente desde AssignedAdvisor (texto) hacia CrmUsers.Id
            using var backfillCmd = connection.CreateCommand();
            backfillCmd.CommandText = """
                UPDATE Contacts
                SET AssignedAdvisorId = (
                    SELECT u.Id FROM CrmUsers u
                    WHERE LOWER(TRIM(u.FullName)) = LOWER(TRIM(Contacts.AssignedAdvisor))
                    LIMIT 1
                )
                WHERE AssignedAdvisorId IS NULL
                  AND TRIM(COALESCE(AssignedAdvisor, '')) != '';
            """;
            backfillCmd.ExecuteNonQuery();
        }
        catch { }

        // Migración idempotente de datos fiscales en Contacts verificando PRAGMA table_info
        using (var contactsColCmd = connection.CreateCommand())
        {
            contactsColCmd.CommandText = "PRAGMA table_info(Contacts);";
            using var reader = contactsColCmd.ExecuteReader();
            var contactCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (reader.Read())
            {
                contactCols.Add(reader.GetString(1));
            }

            if (!contactCols.Contains("ClientRuc"))
            {
                using var addRucCmd = connection.CreateCommand();
                addRucCmd.CommandText = "ALTER TABLE Contacts ADD COLUMN ClientRuc TEXT NOT NULL DEFAULT '';";
                addRucCmd.ExecuteNonQuery();
            }

            if (!contactCols.Contains("ClientCity"))
            {
                using var addCityCmd = connection.CreateCommand();
                addCityCmd.CommandText = "ALTER TABLE Contacts ADD COLUMN ClientCity TEXT NOT NULL DEFAULT '';";
                addCityCmd.ExecuteNonQuery();
            }
        }

        // Limpieza idempotente de alertas fantasma y placeholder sintético de empresa
        using (var cleanupCmd = connection.CreateCommand())
        {
            cleanupCmd.CommandText = """
                UPDATE ConversationSettings
                SET HandoffReason = NULL
                WHERE BotActive = 1 AND HandoffReason IS NOT NULL;

                UPDATE Contacts
                SET Company = ''
                WHERE TRIM(Company) = 'Cliente WhatsApp Directo';
            """;
            cleanupCmd.ExecuteNonQuery();
        }

        using var quoteSchemaCmd = connection.CreateCommand();
        quoteSchemaCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Quotations (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CustomerNumber TEXT NOT NULL,
                CustomerName TEXT,
                TotalAmount REAL NOT NULL,
                Status TEXT DEFAULT 'pendiente',
                ItemsJson TEXT NOT NULL,
                QuoteNumber TEXT,
                Subtotal REAL DEFAULT 0,
                Discount REAL DEFAULT 0,
                IvaAmount REAL DEFAULT 0,
                PaymentTerms TEXT,
                DeliveryNote TEXT,
                AdvisorName TEXT,
                PdfPath TEXT,
                ClientRuc TEXT,
                ClientCity TEXT,
                ClientAddress TEXT,
                IvaRate REAL NOT NULL DEFAULT 15.0,
                SessionId TEXT DEFAULT '',
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP,
                UpdatedAt DATETIME
            );
        """;
        quoteSchemaCmd.ExecuteNonQuery();

        foreach (var alterQuoteSql in new[]
        {
            "ALTER TABLE Quotations ADD COLUMN QuoteNumber TEXT;",
            "ALTER TABLE Quotations ADD COLUMN Subtotal REAL DEFAULT 0;",
            "ALTER TABLE Quotations ADD COLUMN Discount REAL DEFAULT 0;",
            "ALTER TABLE Quotations ADD COLUMN IvaAmount REAL DEFAULT 0;",
            "ALTER TABLE Quotations ADD COLUMN PaymentTerms TEXT;",
            "ALTER TABLE Quotations ADD COLUMN DeliveryNote TEXT;",
            "ALTER TABLE Quotations ADD COLUMN AdvisorName TEXT;",
            "ALTER TABLE Quotations ADD COLUMN PdfPath TEXT;",
            "ALTER TABLE Quotations ADD COLUMN ClientRuc TEXT;",
            "ALTER TABLE Quotations ADD COLUMN ClientCity TEXT;",
            "ALTER TABLE Quotations ADD COLUMN ClientAddress TEXT;",
            "ALTER TABLE Quotations ADD COLUMN ClosedAt DATETIME;",
            "ALTER TABLE Quotations ADD COLUMN LostReason TEXT;",
            "ALTER TABLE Quotations ADD COLUMN ValidityDays INTEGER DEFAULT 7;",
            "ALTER TABLE Quotations ADD COLUMN ValidUntil DATETIME;",
            "ALTER TABLE Quotations ADD COLUMN ParentQuoteId INTEGER;",
            "ALTER TABLE Quotations ADD COLUMN Version INTEGER DEFAULT 1;",
            "ALTER TABLE Quotations ADD COLUMN Origin TEXT DEFAULT 'asesor';",
            "ALTER TABLE Quotations ADD COLUMN SessionId TEXT DEFAULT '';",
            "ALTER TABLE Quotations ADD COLUMN SaleOutcome TEXT;",
            "ALTER TABLE Quotations ADD COLUMN SaleClosedAt DATETIME;",
            "ALTER TABLE Quotations ADD COLUMN SaleLostReason TEXT;",
            "ALTER TABLE Quotations ADD COLUMN SaleClosedBy TEXT;"
        })
        {
            try
            {
                using var alterQuote = connection.CreateCommand();
                alterQuote.CommandText = alterQuoteSql;
                alterQuote.ExecuteNonQuery();
            }
            catch { }
        }

        try
        {
            var existingQuoteCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var quotePragmaCmd = connection.CreateCommand())
            {
                quotePragmaCmd.CommandText = "PRAGMA table_info(Quotations);";
                using var quotePragmaReader = quotePragmaCmd.ExecuteReader();
                while (quotePragmaReader.Read())
                {
                    if (!quotePragmaReader.IsDBNull(1))
                        existingQuoteCols.Add(quotePragmaReader.GetString(1));
                }
            }

            if (!existingQuoteCols.Contains("IvaRate"))
            {
                using var addIvaCmd = connection.CreateCommand();
                addIvaCmd.CommandText = "ALTER TABLE Quotations ADD COLUMN IvaRate REAL NOT NULL DEFAULT 15.0;";
                addIvaCmd.ExecuteNonQuery();
            }

            if (!existingQuoteCols.Contains("UpdatedAt"))
            {
                using var addUpdatedCmd = connection.CreateCommand();
                addUpdatedCmd.CommandText = "ALTER TABLE Quotations ADD COLUMN UpdatedAt DATETIME;";
                addUpdatedCmd.ExecuteNonQuery();
            }
        }
        catch { }

        try
        {
            using var backfillCmd = connection.CreateCommand();
            backfillCmd.CommandText = """
                UPDATE Quotations
                SET ValidityDays = COALESCE(ValidityDays, 7),
                    Version = COALESCE(Version, 1),
                    IvaRate = COALESCE(IvaRate, 15.0),
                    UpdatedAt = COALESCE(UpdatedAt, CreatedAt, CURRENT_TIMESTAMP),
                    Origin = CASE
                        WHEN Origin IS NOT NULL AND Origin != '' THEN Origin
                        ELSE 'asesor'
                    END,
                    ValidUntil = COALESCE(ValidUntil, datetime(COALESCE(CreatedAt, CURRENT_TIMESTAMP), '+' || CAST(COALESCE(ValidityDays, 7) AS TEXT) || ' days'))
                WHERE ValidUntil IS NULL OR ValidityDays IS NULL OR Version IS NULL OR Origin IS NULL OR Origin = '' OR IvaRate IS NULL OR UpdatedAt IS NULL;
            """;
            backfillCmd.ExecuteNonQuery();
        }
        catch { }

        using var advisorSchemaCmd = connection.CreateCommand();
        advisorSchemaCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Advisors (
                PhoneNumber TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                Role TEXT DEFAULT 'advisor',
                MaxDiscountPercent REAL DEFAULT 20.0,
                IsActive INTEGER DEFAULT 1,
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS CommandAuditLog (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                AdvisorPhone TEXT NOT NULL,
                AdvisorName TEXT,
                AdvisorRole TEXT,
                Command TEXT NOT NULL,
                RawText TEXT,
                TargetCustomer TEXT,
                QuoteNumber TEXT,
                Success INTEGER DEFAULT 1,
                ResultSummary TEXT,
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS ProductSubstitutes (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ProductCode TEXT NOT NULL COLLATE NOCASE,
                SubstituteCode TEXT NOT NULL COLLATE NOCASE,
                RelationType TEXT NOT NULL DEFAULT 'equivalente',
                TechnicalNote TEXT DEFAULT '',
                ApprovalStatus TEXT NOT NULL DEFAULT 'approved',
                CreatedBy TEXT NOT NULL DEFAULT '',
                CreatedByUsername TEXT NOT NULL DEFAULT '',
                ReviewedBy TEXT NOT NULL DEFAULT '',
                ReviewedAt DATETIME,
                ReviewNote TEXT NOT NULL DEFAULT '',
                UpdatedBy TEXT NOT NULL DEFAULT '',
                UpdatedAt DATETIME,
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP,
                UNIQUE(ProductCode, SubstituteCode)
            );
            CREATE INDEX IF NOT EXISTS idx_product_substitutes_code ON ProductSubstitutes (ProductCode COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS idx_product_substitutes_sub ON ProductSubstitutes (SubstituteCode COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS idx_product_substitutes_status ON ProductSubstitutes (ApprovalStatus, CreatedAt DESC);

            CREATE TABLE IF NOT EXISTS ProductSubstituteEvents (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SubstituteId INTEGER NOT NULL,
                ProductCode TEXT NOT NULL COLLATE NOCASE,
                SubstituteCode TEXT NOT NULL COLLATE NOCASE,
                Action TEXT NOT NULL,
                ActorUsername TEXT NOT NULL DEFAULT '',
                ActorName TEXT NOT NULL DEFAULT '',
                ActorRole TEXT NOT NULL DEFAULT '',
                Note TEXT DEFAULT '',
                DetailsJson TEXT DEFAULT '',
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
            );
            CREATE INDEX IF NOT EXISTS idx_sub_events_subid ON ProductSubstituteEvents (SubstituteId, CreatedAt DESC);
        """;
        advisorSchemaCmd.ExecuteNonQuery();

        // Ejecutar migración a 3 estados después de crear Advisors y Quotations (BUG-010)
        MigrateQuotationsToThreeStates(connection);

        foreach (var alterSubSql in new[]
        {
            "ALTER TABLE ProductSubstitutes ADD COLUMN ApprovalStatus TEXT NOT NULL DEFAULT 'approved';",
            "ALTER TABLE ProductSubstitutes ADD COLUMN CreatedByUsername TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ProductSubstitutes ADD COLUMN ReviewedBy TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ProductSubstitutes ADD COLUMN ReviewedAt DATETIME;",
            "ALTER TABLE ProductSubstitutes ADD COLUMN ReviewNote TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ProductSubstitutes ADD COLUMN UpdatedBy TEXT NOT NULL DEFAULT '';",
            "ALTER TABLE ProductSubstitutes ADD COLUMN UpdatedAt DATETIME;"
        })
        {
            try
            {
                using var alterSubCmd = connection.CreateCommand();
                alterSubCmd.CommandText = alterSubSql;
                alterSubCmd.ExecuteNonQuery();
            }
            catch { }
        }

        var primaryAdv = AgentOptions.NormalizeEcuadorPhone(
            Environment.GetEnvironmentVariable("ADVISOR_WHATSAPP_NUMBER") ?? "");
        var supervisors = AgentOptions.ParsePhoneSet(Environment.GetEnvironmentVariable("SUPERVISOR_WHATSAPP_NUMBERS"));
        var extraAdvisors = AgentOptions.ParsePhoneSet(Environment.GetEnvironmentVariable("ADDITIONAL_ADVISOR_NUMBERS"));
        var advMax = double.TryParse(Environment.GetEnvironmentVariable("ADVISOR_MAX_DISCOUNT_PCT"), NumberStyles.Any, CultureInfo.InvariantCulture, out var pAdv) && pAdv >= 0
            ? Math.Clamp(pAdv, 0, 50)
            : 20.0;
        var supMax = double.TryParse(Environment.GetEnvironmentVariable("SUPERVISOR_MAX_DISCOUNT_PCT"), NumberStyles.Any, CultureInfo.InvariantCulture, out var pSup) && pSup >= 0
            ? Math.Clamp(pSup, 0, 80)
            : 50.0;

        void SeedAdvisor(string phone, string name, string role, double maxDisc)
        {
            if (string.IsNullOrWhiteSpace(phone)) return;
            using var seedAdvCmd = connection.CreateCommand();
            seedAdvCmd.CommandText = """
                INSERT OR IGNORE INTO Advisors (PhoneNumber, Name, Role, MaxDiscountPercent, IsActive)
                VALUES (@Phone, @Name, @Role, @MaxDisc, 1);
            """;
            seedAdvCmd.Parameters.AddWithValue("@Phone", phone);
            seedAdvCmd.Parameters.AddWithValue("@Name", name);
            seedAdvCmd.Parameters.AddWithValue("@Role", role);
            seedAdvCmd.Parameters.AddWithValue("@MaxDisc", maxDisc);
            seedAdvCmd.ExecuteNonQuery();
        }

        if (!string.IsNullOrWhiteSpace(primaryAdv))
        {
            var isSup = supervisors.Contains(primaryAdv);
            SeedAdvisor(primaryAdv, "Kely Pacalla", isSup ? "supervisor" : "advisor", isSup ? supMax : advMax);
        }
        foreach (var extraPhone in extraAdvisors)
        {
            var isSup = supervisors.Contains(extraPhone);
            SeedAdvisor(extraPhone, $"Asesor {extraPhone[^4..]}", isSup ? "supervisor" : "advisor", isSup ? supMax : advMax);
        }
        foreach (var supPhone in supervisors)
        {
            SeedAdvisor(supPhone, $"Supervisor {supPhone[^4..]}", "supervisor", supMax);
        }

        // 5. Sembrar catálogo inicial verificado de las 6 líneas clave
        SeedCatalogIfEmpty(connection);

        // 6. Verificar integridad del índice FTS5 y reconstruir si hay desfase
        try
        {
            using var chkCmd = connection.CreateCommand();
            chkCmd.CommandText = "SELECT (SELECT COUNT(1) FROM ProductsCatalog), (SELECT COUNT(1) FROM Products_FTS);";
            using var reader = chkCmd.ExecuteReader();
            if (reader.Read())
            {
                var catCount = reader.GetInt64(0);
                var ftsCount = reader.GetInt64(1);
                if (catCount > 0 && catCount != ftsCount)
                {
                    using var rebCmd = connection.CreateCommand();
                    rebCmd.CommandText = "INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');";
                    rebCmd.ExecuteNonQuery();
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO FTS INIT] Reconstruyendo índice por seguridad: {ex.Message}");
            try
            {
                using var rebCmd = connection.CreateCommand();
                rebCmd.CommandText = "INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');";
                rebCmd.ExecuteNonQuery();
            }
            catch { }
        }
    }

    private void SeedCatalogIfEmpty(SqliteConnection connection)
    {
        using var countCmd = connection.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(1) FROM ProductsCatalog;";
        var count = Convert.ToInt64(countCmd.ExecuteScalar() ?? 0);

        if (count > 0) return;

        // Catálogo representativo inicial de las 6 líneas autorizadas de Schneider Electric
        var initialProducts = new List<ProductRecord>
        {
            // 1. DISTRIBUCIÓN ELÉCTRICA
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Distribución Eléctrica",
                Family: "Interruptores Termomagnéticos",
                Series: "Easy9",
                Code: "EZ9F34225",
                Name: "Interruptor Termomagnético Easy9 2P 25A Curva C",
                Description: "Interruptor magnetotérmico para protección contra sobrecargas y cortocircuitos en baja tensión",
                TechnicalSpecs: "{\"Polos\": \"2P\", \"Corriente\": \"25A\", \"Curva\": \"C\", \"PoderCorte\": \"4.5 kA\", \"Tension\": \"230/400V AC\", \"Montaje\": \"Riel DIN\"}",
                Application: "Protección de circuitos de fuerza e iluminación en instalaciones residenciales y comerciales"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Distribución Eléctrica",
                Family: "Interruptores Termomagnéticos",
                Series: "Acti9",
                Code: "A9F74116",
                Name: "Interruptor Termomagnético Acti9 iC60N 1P 16A Curva C",
                Description: "Disyuntor unipolar de alta fiabilidad industrial para protección terciaria e industrial",
                TechnicalSpecs: "{\"Polos\": \"1P\", \"Corriente\": \"16A\", \"Curva\": \"C\", \"PoderCorte\": \"6 kA\", \"Tension\": \"220/240V AC\", \"Montaje\": \"Riel DIN\"}",
                Application: "Cuadros eléctricos de distribución en industria y edificios comerciales de alta exigencia"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Distribución Eléctrica",
                Family: "Interruptores Diferenciales",
                Series: "Easy9",
                Code: "EZ9R34240",
                Name: "Interruptor Diferencial Easy9 2P 40A 30mA",
                Description: "Dispositivo de corriente residual para protección contra contactos directos e indirectos",
                TechnicalSpecs: "{\"Polos\": \"2P\", \"Corriente\": \"40A\", \"Sensibilidad\": \"30mA\", \"Tipo\": \"AC\", \"Tension\": \"230V AC\"}",
                Application: "Seguridad humana contra electrocución y prevención de incendios por corrientes de fuga"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Distribución Eléctrica",
                Family: "Interruptores de Caja Moldeada",
                Series: "ComPact NSXm",
                Code: "LV426100",
                Name: "Interruptor Automático ComPact NSXm 3P 50A 16kA",
                Description: "Interruptor termomagnético en caja moldeada compacto de potencia para acometidas",
                TechnicalSpecs: "{\"Polos\": \"3P\", \"Corriente\": \"50A\", \"PoderCorte\": \"16 kA (380-415V)\", \"Disparador\": \"TMD (Termomagnético Fijo)\"}",
                Application: "Protección y maniobra de acometidas en tableros generales de distribución baja tensión"
            ),

            // 2. AUTOMATIZACIÓN DE PROCESOS
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Automatización de Procesos",
                Family: "Contactores de Potencia",
                Series: "TeSys D",
                Code: "LC1D18M7",
                Name: "Contactor TeSys D 18A 3P Bobina 220V AC",
                Description: "Contactor tripolar para maniobra y arranque de motores en categoría AC-3",
                TechnicalSpecs: "{\"Polos\": \"3P + 1NA + 1NC\", \"CorrienteAC3\": \"18A\", \"PotenciaMotor\": \"7.5 kW (380-400V)\", \"Bobina\": \"220V AC 50/60Hz\"}",
                Application: "Control de motores eléctricos trifásicos en bandas transportadoras, bombas y compresores"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Automatización de Procesos",
                Family: "Contactores de Potencia",
                Series: "TeSys D",
                Code: "LC1D09M7",
                Name: "Contactor TeSys D 9A 3P Bobina 220V AC",
                Description: "Contactor tripolar compacto para cargas inductivas y motores de baja potencia",
                TechnicalSpecs: "{\"Polos\": \"3P + 1NA + 1NC\", \"CorrienteAC3\": \"9A\", \"PotenciaMotor\": \"4 kW (380-400V)\", \"Bobina\": \"220V AC 50/60Hz\"}",
                Application: "Automatización y arranque directo de motores monofásicos y trifásicos ligeros"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Automatización de Procesos",
                Family: "Guardamotores",
                Series: "TeSys Deca",
                Code: "GV2ME14",
                Name: "Guardamotor Magnetotérmico TeSys GV2ME 6-10A",
                Description: "Dispositivo de protección de motor integral contra sobrecargas, cortocircuitos y fallo de fase",
                TechnicalSpecs: "{\"RangoRegulacion\": \"6.0 a 10.0 A\", \"Polos\": \"3P\", \"Accionamiento\": \"Pulsadores I/O\", \"Montaje\": \"Riel DIN\"}",
                Application: "Protección de motores trifásicos de hasta 4kW a 400V contra calentamiento y bloqueo"
            ),

            // 3. RELÉS DE CONTROL
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Relés de Control",
                Family: "Relés Térmicos de Sobrecarga",
                Series: "TeSys Deca",
                Code: "LRD14",
                Name: "Relé Térmico Diferencial TeSys LRD 7-10A",
                Description: "Relé térmico bimetálico de sobrecarga acoplable directamente bajo contactores LC1D",
                TechnicalSpecs: "{\"RangoAjuste\": \"7.0 a 10.0 A\", \"ClaseDisparo\": \"Clase 10A\", \"ContactosAuxiliares\": \"1NA + 1NC\", \"Rearme\": \"Manual o Automático\"}",
                Application: "Protección térmica específica de motores acoplado en cascada a contactor TeSys D"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Relés de Control",
                Family: "Relés Electromecánicos Enchufables",
                Series: "Harmony Relay",
                Code: "RXM4AB2P7",
                Name: "Relé Miniatura Enchufable 4 C/O 6A Bobina 230V AC",
                Description: "Relé de interfaz de 4 contactos conmutados con botón de prueba y LED indicador",
                TechnicalSpecs: "{\"Contactos\": \"4 C/O (Conmutados)\", \"Corriente\": \"6A\", \"TensionBobina\": \"230V AC\", \"BaseCompatible\": \"RXZE2M114\"}",
                Application: "Aislamiento galvánico, multiplicación de contactos y mando en armarios de control"
            ),

            // 4. DRIVES (VARIADORES DE FRECUENCIA)
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Drives",
                Family: "Variadores de Velocidad",
                Series: "Altivar 12",
                Code: "ATV12H075M2",
                Name: "Variador de Frecuencia Altivar 12 0.75kW (1 HP) 220V Monofásico",
                Description: "Convertidor de frecuencia compacto para control de velocidad en motores trifásicos asíncronos",
                TechnicalSpecs: "{\"Potencia\": \"0.75 kW / 1.0 HP\", \"Entrada\": \"Monofásica 200-240V AC\", \"Salida\": \"Trifásica 0-240V\", \"FiltroEMC\": \"Integrado\"}",
                Application: "Control de velocidad y rampas suaves en ventiladores, bombas de agua y cintas transportadoras pequeñas"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Drives",
                Family: "Variadores de Velocidad",
                Series: "Altivar 320",
                Code: "ATV320U15N4B",
                Name: "Variador de Frecuencia Altivar 320 Book 1.5kW (2 HP) 380-500V Trifásico",
                Description: "Variador de velocidad vectorial de alto rendimiento para maquinaria industrial compleja",
                TechnicalSpecs: "{\"Potencia\": \"1.5 kW / 2.0 HP\", \"Entrada\": \"Trifásica 380-500V AC\", \"Comunicacion\": \"Modbus RTU / CANopen\", \"Seguridad\": \"SIL 3 / PLe integrado\"}",
                Application: "Embalaje, grúas ligeras, bombas centrífugas y maquinaria industrial de manufactura"
            ),

            // 5. UNIDADES DE MANDO Y SEÑALIZACIÓN
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Unidades de Mando y Señalización",
                Family: "Pulsadores y Pilotos",
                Series: "Harmony XB4",
                Code: "XB4BA31",
                Name: "Pulsador Metálico Rasante Verde 1NA Ø22mm",
                Description: "Pulsador con bisel metálico cromado de retorno por resorte para tableros industriales",
                TechnicalSpecs: "{\"Diametro\": \"22 mm\", \"Color\": \"Verde\", \"Contactos\": \"1 NA (Normalmente Abierto)\", \"GradoProteccion\": \"IP66 / IP69K\", \"Material\": \"Metálico Cromado\"}",
                Application: "Mando y arranque de maquinaria en tableros de control con exigencia mecánica severa"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Unidades de Mando y Señalización",
                Family: "Paradas de Emergencia",
                Series: "Harmony XB4",
                Code: "XB4BS542",
                Name: "Parada de Emergencia Seta Ø40mm Desenganche por Giro 1NC",
                Description: "Botón tipo hongo de seguridad para parada de emergencia con enclavamiento mecánico",
                TechnicalSpecs: "{\"Diametro\": \"Seta 40mm / Montaje 22mm\", \"Color\": \"Rojo\", \"Contactos\": \"1 NC (Apertura Positiva)\", \"Desenganche\": \"Por giro\", \"Norma\": \"ISO 13850 / IEC 60947-5-5\"}",
                Application: "Seguridad industrial y paro de emergencia obligatorio en armarios de máquinas e instalaciones"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Unidades de Mando y Señalización",
                Family: "Pilotos Luminosos",
                Series: "Harmony XB4",
                Code: "XB4BVB4",
                Name: "Piloto LED Monobloc Rojo 24V AC/DC Ø22mm",
                Description: "Indicador luminoso LED integrado de alta luminosidad y larga vida útil",
                TechnicalSpecs: "{\"Diametro\": \"22 mm\", \"Color\": \"Rojo\", \"Tension\": \"24V AC/DC\", \"Consumo\": \"Bajo (<18mA)\", \"GradoProteccion\": \"IP66\"}",
                Application: "Señalización de estado de alarma, falla o parada en tableros eléctricos y pupitres"
            ),

            // 6. CELDAS DE PROTECCIÓN Y ENVOLVENTES
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Celdas de Protección",
                Family: "Cajas y Armarios Metálicos",
                Series: "Spacial CRN",
                Code: "NSYCRN54200",
                Name: "Armario Metálico Spacial CRN 500x400x200mm IP66",
                Description: "Caja de acero soldada monobloc con puerta ciega y placa de montaje lisa incluida",
                TechnicalSpecs: "{\"Dimensiones\": \"500 x 400 x 200 mm\", \"GradoProteccion\": \"IP66 / IK10\", \"Material\": \"Acero laminado pintura epoxi gris RAL 7035\", \"Cierre\": \"Doble barra 3mm\"}",
                Application: "Alojamiento y protección de tableros de automatización, maniobra y distribución en ambientes industriales"
            ),
            new(
                Brand: "Schneider Electric",
                BusinessLine: "Celdas de Protección",
                Family: "Cuadros Modulares",
                Series: "Pragma",
                Code: "PRA10218",
                Name: "Cuadro de Distribución Pragma Superficie 2 Filas 36 Módulos",
                Description: "Cofre termoplástico para aparamenta modular con puerta transparente y rieles DIN regulables",
                TechnicalSpecs: "{\"Capacidad\": \"36 módulos (2x18)\", \"Montaje\": \"Superficie\", \"GradoProteccion\": \"IP40 (con puerta) / IK08\", \"Corriente\": \"Hasta 125A\"}",
                Application: "Tableros de distribución secundaria en locales comerciales, edificios y centros técnicos"
            )
        };

        using var transaction = connection.BeginTransaction();
        foreach (var p in initialProducts)
        {
            using var insertCmd = connection.CreateCommand();
            insertCmd.Transaction = transaction;
            insertCmd.CommandText = """
                INSERT OR REPLACE INTO ProductsCatalog (Brand, BusinessLine, Family, Series, Code, Name, Description, TechnicalSpecs, Application, Status)
                VALUES (@Brand, @BusinessLine, @Family, @Series, @Code, @Name, @Description, @TechnicalSpecs, @Application, @Status);
            """;
            insertCmd.Parameters.AddWithValue("@Brand", p.Brand);
            insertCmd.Parameters.AddWithValue("@BusinessLine", p.BusinessLine);
            insertCmd.Parameters.AddWithValue("@Family", p.Family);
            insertCmd.Parameters.AddWithValue("@Series", p.Series ?? "");
            insertCmd.Parameters.AddWithValue("@Code", p.Code);
            insertCmd.Parameters.AddWithValue("@Name", p.Name);
            insertCmd.Parameters.AddWithValue("@Description", p.Description ?? "");
            insertCmd.Parameters.AddWithValue("@TechnicalSpecs", p.TechnicalSpecs ?? "{}");
            insertCmd.Parameters.AddWithValue("@Application", p.Application ?? "");
            insertCmd.Parameters.AddWithValue("@Status", p.Status);
            insertCmd.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static ProductRecord ReadProductRecord(SqliteDataReader reader) => new(
        Brand: reader.GetString(0),
        BusinessLine: reader.GetString(1),
        Family: reader.GetString(2),
        Series: reader.IsDBNull(3) ? "" : reader.GetString(3),
        Code: reader.GetString(4),
        Name: reader.GetString(5),
        Description: reader.IsDBNull(6) ? "" : reader.GetString(6),
        TechnicalSpecs: reader.IsDBNull(7) ? "{}" : reader.GetString(7),
        Application: reader.IsDBNull(8) ? "" : reader.GetString(8),
        Status: reader.IsDBNull(9) ? "Disponible" : reader.GetString(9),
        SearchCount: reader.IsDBNull(10) ? 0 : reader.GetInt32(10),
        Price: reader.IsDBNull(11) ? 0.0 : reader.GetDouble(11),
        Stock: reader.IsDBNull(12) ? 0 : reader.GetInt32(12),
        Unit: reader.IsDBNull(13) ? "Unid." : reader.GetString(13),
        SubstituteCode: reader.FieldCount > 14 && !reader.IsDBNull(14) ? reader.GetString(14) : "",
        PriceUpdatedAt: reader.FieldCount > 15 && !reader.IsDBNull(15) ? reader.GetString(15) : ""
    );

    /// <summary>
    /// Búsqueda de alta velocidad por Código Exacto (B-Tree Seek en &lt; 0.5 ms para Compras).
    /// </summary>
    public async Task<ProductRecord?> GetProductByExactCodeAsync(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;

        var cleanCode = code.Trim().ToUpperInvariant();
        try
        {
            await using var connection = await OpenConnectionAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT Brand, BusinessLine, Family, Series, Code, Name, Description, TechnicalSpecs, Application, Status,
                       COALESCE(SearchCount, 0), COALESCE(Price, 0.0), COALESCE(Stock, 0), COALESCE(Unit, 'Unid.'),
                       COALESCE(SubstituteCode, ''), COALESCE(PriceUpdatedAt, '')
                FROM ProductsCatalog
                WHERE Code = @Code COLLATE NOCASE
                LIMIT 1;
            """;
            cmd.Parameters.AddWithValue("@Code", cleanCode);
            cmd.Prepare();

            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                return ReadProductRecord(reader);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR DB CODE SEEK] Error al buscar por código {cleanCode}: {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Busca producto por código exacto soportando búsqueda con o sin prefijo PEMK-.
    /// </summary>
    public async Task<ProductRecord?> GetProductByCodeAsync(string code)
    {
        var hit = await GetProductByExactCodeAsync(code);
        if (hit != null) return hit;

        var clean = (code ?? "").Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(clean)) return null;

        if (!clean.StartsWith("PEMK-", StringComparison.Ordinal))
        {
            var withPrefix = await GetProductByExactCodeAsync($"PEMK-{clean}");
            if (withPrefix != null) return withPrefix;
        }
        else if (clean.Length > 5)
        {
            return await GetProductByExactCodeAsync(clean[5..]);
        }

        return null;
    }

    // Diccionario de sinónimos y stopwords centralizado en CatalogSynonyms.cs

    /// <summary>
    /// Búsqueda inteligente de alto rendimiento con SQLite FTS5 (Full-Text Search BM25) para Técnicos y Compras.
    /// Incorpora telemetría de demanda (SearchCount) para priorizar las soluciones más solicitadas por el mercado.
    /// Resuelve consultas complejas en < 2 ms con consumo mínimo de recursos.
    /// </summary>
    public async Task<List<ProductRecord>> SearchProductsAsync(string query, int limit = 5, string? customerNumber = null)
    {
        var results = new List<ProductRecord>();
        if (string.IsNullOrWhiteSpace(query)) return results;

        var cleanQuery = query.Trim();

        // 1. Paso rápido: Si la consulta es una palabra corta que parece un código exacto (ej: EZ9F34225, PEMK-GRP-045)
        if (cleanQuery.Length >= 4 && !cleanQuery.Contains(' '))
        {
            var exactMatch = await GetProductByCodeAsync(cleanQuery);
            if (exactMatch != null)
            {
                results.Add(exactMatch);
                _ = Task.Run(() => RecordSearchTelemetryAsync(results, cleanQuery, customerNumber));
                return results;
            }
        }

        try
        {
            await using var connection = await OpenConnectionAsync();

            // 2. Extraer términos significativos filtrando stopwords, limpiando símbolos (#, .) y expandiendo sinónimos
            var splitSeparators = new[] { ' ', ',', '.', ';', '?', '!', '(', ')', '"', '\'', '-', '/', '\\', '#', ':', '+' };
            var cleanedPieces = cleanQuery
                .Split(splitSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => new string(w.Where(ch => char.IsLetterOrDigit(ch)).ToArray()))
                .Where(w => !string.IsNullOrWhiteSpace(w))
                .ToList();

            var rawTokens = cleanedPieces
                .Where(w => w.Length >= 2 && !CatalogSynonyms.SearchStopWords.Contains(w))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();

            var scoringTokens = cleanedPieces
                .Where(w => !CatalogSynonyms.SearchStopWords.Contains(w) && (w.Length >= 2 || char.IsDigit(w[0])))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();

            if (rawTokens.Count == 0)
            {
                rawTokens = cleanedPieces
                    .Where(w => w.Length >= 2)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(4)
                    .ToList();
            }

            if (rawTokens.Count == 0) return results;

            var ftsTokens = new List<string>();
            foreach (var token in rawTokens)
            {
                if (CatalogSynonyms.SearchSynonyms.TryGetValue(token, out var syns))
                {
                    var synTerms = syns
                        .Select(s => new string(s.Where(ch => char.IsLetterOrDigit(ch) || ch == '-').ToArray()))
                        .Where(s => s.Length >= 2)
                        .Select(s => s.Contains('-') ? $"\"{s}\"" : $"{s}*")
                        .ToList();
                    synTerms.Insert(0, $"{token}*");
                    ftsTokens.Add($"({string.Join(" OR ", synTerms)})");
                }
                else
                {
                    ftsTokens.Add($"{token}*");
                }
            }

            // Ensamblar consulta FTS5 con operador OR, traer un pool amplio y priorizar coincidencia múltiple + ítems cotizables (Price > 0)
            var ftsMatchQuery = string.Join(" OR ", ftsTokens);
            var candidatePool = new List<ProductRecord>();

            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    SELECT p.Brand, p.BusinessLine, p.Family, p.Series, p.Code, p.Name, p.Description, p.TechnicalSpecs, p.Application, p.Status,
                           COALESCE(p.SearchCount, 0), COALESCE(p.Price, 0.0), COALESCE(p.Stock, 0), COALESCE(p.Unit, 'Unid.'),
                           COALESCE(p.SubstituteCode, ''), COALESCE(p.PriceUpdatedAt, '')
                    FROM Products_FTS f
                    JOIN ProductsCatalog p ON p.Id = f.rowid
                    WHERE Products_FTS MATCH @FtsQuery
                    ORDER BY rank ASC, CASE WHEN COALESCE(p.Price, 0) > 0 THEN 0 ELSE 1 END, p.SearchCount DESC
                    LIMIT @FetchLimit;
                """;
                cmd.Parameters.AddWithValue("@FtsQuery", ftsMatchQuery);
                cmd.Parameters.AddWithValue("@FetchLimit", Math.Max(limit * 5, 25));
                cmd.Prepare();

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    candidatePool.Add(ReadProductRecord(reader));
                }
            }
            catch (Exception ftsEx)
            {
                Console.WriteLine($"[AVISO FTS AUTO-REPAIR] Error en consulta FTS '{ftsMatchQuery}': {ftsEx.Message}. Reparando índice...");
                try
                {
                    await using var fixCmd = connection.CreateCommand();
                    fixCmd.CommandText = "INSERT INTO Products_FTS(Products_FTS) VALUES('rebuild');";
                    await fixCmd.ExecuteNonQueryAsync();
                }
                catch { }
            }

            if (candidatePool.Count > 0)
            {
                var queryLow = cleanQuery.ToLowerInvariant();
                var asksBulkPack = queryLow.Contains("rollo") || queryLow.Contains("caja") || queryLow.Contains("carrete");

                int ScoreCandidate(ProductRecord p)
                {
                    var haystack = $"{p.Code} {p.Name} {p.Brand} {p.Series} {p.Family}".ToLowerInvariant();
                    int score = 0;
                    foreach (var tok in scoringTokens)
                    {
                        var t = tok.ToLowerInvariant();
                        if (haystack.Contains(t, StringComparison.Ordinal))
                        {
                            score += t.Length >= 3 ? 3 : 2;
                        }
                        else if (CatalogSynonyms.SearchSynonyms.TryGetValue(t, out var syns) &&
                                 syns.Any(s => haystack.Contains(s.ToLowerInvariant(), StringComparison.Ordinal)))
                        {
                            score += 2;
                        }
                    }

                    if (!asksBulkPack)
                    {
                        var commercialUnit = AgentOptions.ResolveCommercialUnit(p);
                        var nameUp = (p.Name ?? string.Empty).ToUpperInvariant();
                        if (string.Equals(commercialUnit, "metro", StringComparison.OrdinalIgnoreCase) && !nameUp.Contains("ROLLO"))
                        {
                            score += 2;
                        }
                    }
                    return score;
                }

                results = candidatePool
                    .Select((p, idx) => new { Product = p, Score = ScoreCandidate(p), HasPrice = p.Price > 0.0 ? 1 : 0, Index = idx })
                    .OrderByDescending(x => x.Score)
                    .ThenByDescending(x => x.HasPrice)
                    .ThenBy(x => x.Index)
                    .Take(limit)
                    .Select(x => x.Product)
                    .ToList();
            }

            // 3. Fallback Seguro: Si FTS5 no devolvió coincidencias o falló, hacemos un escaneo de índice LIKE
            if (results.Count == 0)
            {
                var fallbackWords = rawTokens.Where(w => w.Length >= 3).Take(4).ToList();

                if (fallbackWords.Count > 0)
                {
                    var whereClauses = new List<string>();
                    await using var fallbackCmd = connection.CreateCommand();

                    for (int i = 0; i < fallbackWords.Count; i++)
                    {
                        var param = $"@kw{i}";
                        whereClauses.Add($"(Code LIKE {param} OR Name LIKE {param} OR Series LIKE {param} OR Family LIKE {param})");
                        fallbackCmd.Parameters.AddWithValue(param, $"%{fallbackWords[i]}%");
                    }

                    fallbackCmd.CommandText = $"""
                        SELECT Brand, BusinessLine, Family, Series, Code, Name, Description, TechnicalSpecs, Application, Status,
                               COALESCE(SearchCount, 0), COALESCE(Price, 0.0), COALESCE(Stock, 0), COALESCE(Unit, 'Unid.'),
                               COALESCE(SubstituteCode, ''), COALESCE(PriceUpdatedAt, '')
                        FROM ProductsCatalog
                        WHERE {string.Join(" OR ", whereClauses)}
                        ORDER BY CASE WHEN COALESCE(Price, 0) > 0 THEN 0 ELSE 1 END, SearchCount DESC
                        LIMIT @Limit;
                    """;
                    fallbackCmd.Parameters.AddWithValue("@Limit", limit);
                    fallbackCmd.Prepare();

                    await using var fbReader = await fallbackCmd.ExecuteReaderAsync();
                    while (await fbReader.ReadAsync())
                    {
                        results.Add(ReadProductRecord(fbReader));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR DB SEARCH] Error general en búsqueda de productos para '{cleanQuery}': {ex.Message}");
        }

        // 4. Registro Asíncrono de Telemetría de Demanda (Background Task, Cero Latencia)
        if (results.Count > 0)
        {
            _ = Task.Run(() => RecordSearchTelemetryAsync(results, cleanQuery, customerNumber));
        }

        return results;
    }

    private async Task<SqliteConnection> OpenConnectionAsync()
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync();
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = """
            PRAGMA busy_timeout = 5000;
            PRAGMA foreign_keys = ON;
            PRAGMA synchronous = NORMAL;
            PRAGMA cache_size = -16000;
            PRAGMA temp_store = MEMORY;
        """;
        await pragma.ExecuteNonQueryAsync();
        return connection;
    }

    private static void MigrateQuotationsToThreeStates(SqliteConnection connection)
    {
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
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

            CREATE INDEX IF NOT EXISTS idx_qsh_quote_date
                ON QuotationStatusHistory (QuotationId, CreatedAt DESC);

            CREATE INDEX IF NOT EXISTS idx_quotations_status_advisor
                ON Quotations (Status, AdvisorName);

            CREATE INDEX IF NOT EXISTS idx_quotations_parent
                ON Quotations (ParentQuoteId);

            CREATE INDEX IF NOT EXISTS idx_quotations_created_status
                ON Quotations (CreatedAt DESC, Status, AdvisorName);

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

            UPDATE Quotations
            SET AdvisorName = NULL
            WHERE AdvisorName LIKE '%(Borrador IA)%'
               OR TRIM(COALESCE(AdvisorName, '')) = '';

            UPDATE QuotationStatusHistory
            SET ReasonNote = NULL
            WHERE ReasonNote LIKE 'Migración inicial%'
               OR ReasonNote LIKE 'Migracion inicial%'
               OR ReasonNote LIKE '%(estado origen:%';

            UPDATE Contacts
            SET AssignedAdvisor = 'Kely Pacalla'
            WHERE LOWER(TRIM(COALESCE(AssignedAdvisor, ''))) = 'ing. kely pacalla';

            UPDATE Quotations
            SET AdvisorName = 'Kely Pacalla'
            WHERE LOWER(TRIM(COALESCE(AdvisorName, ''))) = 'ing. kely pacalla';

            UPDATE QuotationStatusHistory
            SET ActorName = 'Kely Pacalla'
            WHERE LOWER(TRIM(COALESCE(ActorName, ''))) = 'ing. kely pacalla';

            UPDATE Advisors
            SET Name = 'Kely Pacalla'
            WHERE LOWER(TRIM(COALESCE(Name, ''))) = 'ing. kely pacalla';
        """;
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    public static string NormalizeActorType(string? actorType, string fallback = "advisor")
    {
        var clean = (actorType ?? string.Empty).Trim().ToLowerInvariant();
        return clean switch
        {
            "ia" => "ia",
            "advisor" => "advisor",
            "sales_manager" or "supervisor" => "sales_manager",
            "system" => "system",
            _ => fallback
        };
    }

    public static bool IsValidCancelReasonCode(string? reasonCode) =>
        reasonCode is "client_not_interested" or "client_new_quote" or "pending_abandoned" or "advisor_cancelled";

    public static async Task RecordQuotationStatusChangeAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        int quotationId,
        string? fromStatus,
        string toStatus,
        string actorType,
        string actorName,
        string? reasonCode = null,
        string? reasonNote = null)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO QuotationStatusHistory (
                QuotationId, FromStatus, ToStatus, ActorType, ActorName, ReasonCode, ReasonNote, CreatedAt
            )
            VALUES (
                @QuotationId, @FromStatus, @ToStatus, @ActorType, @ActorName, @ReasonCode, @ReasonNote, CURRENT_TIMESTAMP
            );
        """;
        cmd.Parameters.AddWithValue("@QuotationId", quotationId);
        cmd.Parameters.AddWithValue("@FromStatus", string.IsNullOrWhiteSpace(fromStatus) ? DBNull.Value : fromStatus.Trim());
        cmd.Parameters.AddWithValue("@ToStatus", toStatus.Trim());
        cmd.Parameters.AddWithValue("@ActorType", NormalizeActorType(actorType));
        cmd.Parameters.AddWithValue("@ActorName", string.IsNullOrWhiteSpace(actorName) ? "Sistema automático" : actorName.Trim());
        cmd.Parameters.AddWithValue("@ReasonCode", string.IsNullOrWhiteSpace(reasonCode) ? DBNull.Value : reasonCode.Trim());
        cmd.Parameters.AddWithValue("@ReasonNote", string.IsNullOrWhiteSpace(reasonNote) ? DBNull.Value : reasonNote.Trim());
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Registra un identificador único de mensaje (wamid) para evitar reintentos duplicados del webhook.
    /// </summary>
    public async Task<bool> TryMarkMessageProcessedAsync(string messageId, string customerNumber)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return true;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO ProcessedWebhookMessages (MessageId, CustomerNumber)
                VALUES (@MessageId, @CustomerNumber);
            """;
            cmd.Parameters.AddWithValue("@MessageId", messageId.Trim());
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            var affected = await cmd.ExecuteNonQueryAsync();

            if (affected > 0 && Random.Shared.Next(25) == 0)
            {
                await using var pruneCmd = connection.CreateCommand();
                pruneCmd.CommandText = "DELETE FROM ProcessedWebhookMessages WHERE ProcessedAt < datetime('now', '-3 days');";
                await pruneCmd.ExecuteNonQueryAsync();
            }

            return affected > 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO IDEMPOTENCIA] No se pudo verificar wamid '{messageId}': {ex.Message}");
            return true;
        }
    }

    /// <summary>
    /// Crea o actualiza la ficha del contacto en Contacts y asegura su fila en ConversationSettings.
    /// </summary>
    public async Task UpsertContactOnIncomingMessageAsync(string customerNumber, string? profileName, string messagePreview, bool incrementUnread = true)
    {
        try
        {
            var cleanPreview = messagePreview.Length > 240 ? messagePreview[..240] : messagePreview;
            var fallbackName = string.IsNullOrWhiteSpace(profileName) ? $"Cliente {customerNumber}" : profileName.Trim();

            await using var connection = await OpenConnectionAsync();

            var isNewLead = false;
            await using (var existsCmd = connection.CreateCommand())
            {
                existsCmd.CommandText = "SELECT 1 FROM Contacts WHERE CustomerNumber = @CustomerNumber LIMIT 1;";
                existsCmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
                var existsObj = await existsCmd.ExecuteScalarAsync();
                isNewLead = existsObj == null || existsObj == DBNull.Value;
            }

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Contacts (CustomerNumber, Name, Company, Channel, Stage, AssignedAdvisor, AssignedAdvisorId, DealValue, UnreadCount, LastMessage, LastMessageAt)
                VALUES (@CustomerNumber, @Name, '', 'whatsapp', 'lead', '', NULL, 0.0, @InitialUnread, @LastMessage, CURRENT_TIMESTAMP)
                ON CONFLICT(CustomerNumber) DO UPDATE SET
                    Name = CASE
                        WHEN @HasProfileName = 1 AND (Contacts.Name LIKE 'Cliente %' OR Contacts.Name = '' OR Contacts.Name IS NULL)
                        THEN @Name
                        ELSE Contacts.Name
                    END,
                    UnreadCount = CASE WHEN @IncrementUnread = 1 THEN COALESCE(Contacts.UnreadCount, 0) + 1 ELSE COALESCE(Contacts.UnreadCount, 0) END,
                    LastMessage = @LastMessage,
                    LastMessageAt = CURRENT_TIMESTAMP;

                INSERT OR IGNORE INTO ConversationSettings (CustomerNumber, BotActive, Priority, InactivityNudgeSent)
                VALUES (@CustomerNumber, 1, 'normal', 0);

                UPDATE ConversationSettings
                SET InactivityNudgeSent = 0,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE CustomerNumber = @CustomerNumber;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@Name", fallbackName);
            cmd.Parameters.AddWithValue("@HasProfileName", string.IsNullOrWhiteSpace(profileName) ? 0 : 1);
            cmd.Parameters.AddWithValue("@InitialUnread", incrementUnread ? 1 : 0);
            cmd.Parameters.AddWithValue("@IncrementUnread", incrementUnread ? 1 : 0);
            cmd.Parameters.AddWithValue("@LastMessage", cleanPreview);
            await cmd.ExecuteNonQueryAsync();

            if (isNewLead)
            {
                var isAdvisorPhone = await GetAuthorizedAdvisorAsync(customerNumber) != null;
                if (!isAdvisorPhone)
                {
                    await CreateInAppNotificationAsync(
                        recipientUserId: null,
                        recipientRole: "sales_manager",
                        type: "new_lead_unassigned",
                        customerNumber: customerNumber,
                        title: "Nuevo cliente sin asignar",
                        body: $"{fallbackName} ({customerNumber}): {cleanPreview}");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO CONTACTO] Error actualizando Contacts para '{customerNumber}': {ex.Message}");
        }
    }

    /// <summary>
    /// Actualiza la vista previa del último mensaje del contacto (respuesta IA o de asesora).
    /// </summary>
    public async Task UpdateContactLastMessageAsync(string customerNumber, string messagePreview, bool resetUnread = false)
    {
        try
        {
            var cleanPreview = messagePreview.Length > 240 ? messagePreview[..240] : messagePreview;
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE Contacts
                SET LastMessage = @LastMessage,
                    LastMessageAt = CURRENT_TIMESTAMP,
                    UnreadCount = CASE WHEN @ResetUnread = 1 THEN 0 ELSE COALESCE(UnreadCount, 0) END
                WHERE CustomerNumber = @CustomerNumber;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@LastMessage", cleanPreview);
            cmd.Parameters.AddWithValue("@ResetUnread", resetUnread ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO CONTACTO] Error actualizando LastMessage para '{customerNumber}': {ex.Message}");
        }
    }

    /// <summary>
    /// Rellena de forma no destructiva los datos vacíos del contacto (Company, ClientRuc, ClientCity) sin sobrescribir ediciones previas.
    /// </summary>
    public async Task EnrichContactProfileNonDestructiveAsync(
        string customerNumber,
        string? company,
        string? clientRuc,
        string? clientCity)
    {
        static string? CleanValue(string? raw, bool rejectGenericClient = false)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            var v = raw.Trim();
            if (v.Equals("N/A", StringComparison.OrdinalIgnoreCase) ||
                v.Equals("POR DEFINIR", StringComparison.OrdinalIgnoreCase) ||
                v.Equals("-", StringComparison.OrdinalIgnoreCase) ||
                v.Equals("S/N", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (rejectGenericClient &&
                (v.StartsWith("Cliente ", StringComparison.OrdinalIgnoreCase) ||
                 v.Equals("Cliente WhatsApp Directo", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            return v;
        }

        var cleanCompany = CleanValue(company, rejectGenericClient: true);
        var cleanRuc = CleanValue(clientRuc);
        if (cleanRuc != null)
        {
            var idCheck = Services.CustomerDataValidator.ValidateEcuadorId(cleanRuc);
            cleanRuc = idCheck.IsValid ? idCheck.NormalizedValue : null;
        }
        var cleanCity = CleanValue(clientCity);
        if (cleanCompany == null && cleanRuc == null && cleanCity == null) return;

        try
        {
            await using var connection = await OpenConnectionAsync();

            var allowOverwriteRuc = false;
            if (cleanRuc != null)
            {
                await using var checkCmd = connection.CreateCommand();
                checkCmd.CommandText = "SELECT COALESCE(ClientRuc, '') FROM Contacts WHERE CustomerNumber = @CustomerNumber LIMIT 1;";
                checkCmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
                var existingRuc = (await checkCmd.ExecuteScalarAsync())?.ToString() ?? string.Empty;
                allowOverwriteRuc =
                    string.IsNullOrWhiteSpace(existingRuc) ||
                    !Services.CustomerDataValidator.ValidateEcuadorId(existingRuc).IsValid;
            }

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE Contacts
                SET Company = CASE WHEN TRIM(COALESCE(Company, '')) = '' AND @Company IS NOT NULL THEN @Company ELSE Company END,
                    ClientRuc = CASE WHEN @AllowOverwriteRuc = 1 AND @Ruc IS NOT NULL THEN @Ruc ELSE ClientRuc END,
                    ClientCity = CASE WHEN TRIM(COALESCE(ClientCity, '')) = '' AND @City IS NOT NULL THEN @City ELSE ClientCity END
                WHERE CustomerNumber = @CustomerNumber;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@Company", (object?)cleanCompany ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Ruc", (object?)cleanRuc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@AllowOverwriteRuc", allowOverwriteRuc ? 1 : 0);
            cmd.Parameters.AddWithValue("@City", (object?)cleanCity ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO CONTACTO] Error enriqueciendo perfil para '{customerNumber}': {ex.Message}");
        }
    }

    /// <summary>
    /// Lee el estado actual del control Bot IA vs. Asesor Humano para una conversación.
    /// </summary>
    public async Task<ConversationState> GetConversationStateAsync(string customerNumber)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT
                    COALESCE(s.BotActive, 1),
                    COALESCE(s.Priority, 'normal'),
                    COALESCE(c.Stage, 'lead'),
                    COALESCE(c.Name, @DefaultName),
                    s.InternalNotes,
                    s.HandoffReason,
                    s.LastNotifiedAt,
                    COALESCE(c.DealValue, 0.0),
                    c.LostReason,
                    c.LastMessageAt,
                    s.UpdatedAt,
                    COALESCE(c.AssignedAdvisor, ''),
                    COALESCE(c.ClientRuc, ''),
                    COALESCE(c.ClientCity, ''),
                    COALESCE(s.ActiveSessionId, ''),
                    s.ContextResetAt,
                    COALESCE(s.ContextResetAfterMessageId, 0),
                    c.AssignedAdvisorId,
                    (SELECT MAX(ch.CreatedAt) FROM ChatHistory ch WHERE ch.CustomerNumber = base.Num AND ch.Role = 'agent')
                FROM (SELECT @CustomerNumber AS Num) base
                LEFT JOIN Contacts c ON c.CustomerNumber = base.Num
                LEFT JOIN ConversationSettings s ON s.CustomerNumber = base.Num
                LIMIT 1;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@DefaultName", $"Cliente {customerNumber}");

            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                static DateTime? ParseUtc(SqliteDataReader r, int idx)
                {
                    if (r.IsDBNull(idx)) return null;
                    var rawDt = r.GetString(idx);
                    return DateTime.TryParse(rawDt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)
                        ? parsed
                        : null;
                }

                var lastNotified = ParseUtc(reader, 6);
                var lastMessageAt = ParseUtc(reader, 9);
                var settingsUpdatedAt = ParseUtc(reader, 10);
                var contextResetAt = ParseUtc(reader, 15);
                return new ConversationState(
                    CustomerNumber: customerNumber,
                    BotActive: reader.GetInt32(0) != 0,
                    Priority: reader.GetString(1),
                    Stage: reader.GetString(2),
                    Name: reader.GetString(3),
                    InternalNotes: reader.IsDBNull(4) ? null : reader.GetString(4),
                    HandoffReason: reader.IsDBNull(5) ? null : reader.GetString(5),
                    LastNotifiedAt: lastNotified,
                    DealValue: reader.GetDouble(7),
                    LostReason: reader.IsDBNull(8) ? null : reader.GetString(8),
                    LastMessageAt: lastMessageAt,
                    SettingsUpdatedAt: settingsUpdatedAt,
                    AssignedAdvisor: reader.IsDBNull(11) ? "" : reader.GetString(11),
                    ClientRuc: reader.IsDBNull(12) ? "" : reader.GetString(12),
                    ClientCity: reader.IsDBNull(13) ? "" : reader.GetString(13),
                    ActiveSessionId: reader.IsDBNull(14) ? "" : reader.GetString(14),
                    ContextResetAt: contextResetAt,
                    ContextResetAfterMessageId: reader.IsDBNull(16) ? 0 : reader.GetInt64(16),
                    AssignedAdvisorId: reader.IsDBNull(17) ? null : reader.GetInt32(17),
                    LastAgentMessageAt: ParseUtc(reader, 18)
                );
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR ESTADO] No se pudo leer estado de '{customerNumber}': {ex.Message}");
        }

        return new ConversationState(customerNumber, true, "normal", "lead", $"Cliente {customerNumber}", null, null, null);
    }

    /// <summary>
    /// Actualiza selectivamente los campos de estado de sesión/traspaso de un cliente.
    /// </summary>
    public async Task SetConversationStateAsync(
        string customerNumber,
        bool? botActive = null,
        string? priority = null,
        string? stage = null,
        string? internalNotes = null,
        string? handoffReason = null,
        bool markNotified = false)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO Contacts (CustomerNumber, Name, Company, Channel, Stage, AssignedAdvisor, AssignedAdvisorId, DealValue, UnreadCount, LastMessageAt)
                VALUES (@CustomerNumber, @DefaultName, '', 'whatsapp', COALESCE(@Stage, 'lead'), '', NULL, 0.0, 0, CURRENT_TIMESTAMP);

                INSERT OR IGNORE INTO ConversationSettings (CustomerNumber, BotActive, Priority, InactivityNudgeSent)
                VALUES (@CustomerNumber, 1, 'normal', 0);

                UPDATE ConversationSettings
                SET BotActive = COALESCE(@BotActive, BotActive),
                    Priority = COALESCE(@Priority, Priority),
                    InternalNotes = COALESCE(@InternalNotes, InternalNotes),
                    InactivityNudgeSent = CASE WHEN @BotActive = 1 THEN 0 ELSE InactivityNudgeSent END,
                    HandoffReason = CASE
                        WHEN @BotActive = 1 THEN NULL
                        ELSE COALESCE(@HandoffReason, HandoffReason)
                    END,
                    LastNotifiedAt = CASE WHEN @MarkNotified = 1 THEN CURRENT_TIMESTAMP ELSE LastNotifiedAt END,
                    UpdatedAt = CASE
                        WHEN @BotActive IS NOT NULL THEN CURRENT_TIMESTAMP
                        ELSE UpdatedAt
                    END
                WHERE CustomerNumber = @CustomerNumber;

                UPDATE Contacts
                SET Stage = COALESCE(@Stage, Stage)
                WHERE CustomerNumber = @CustomerNumber AND @Stage IS NOT NULL;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@DefaultName", $"Cliente {customerNumber}");
            cmd.Parameters.AddWithValue("@BotActive", botActive.HasValue ? (botActive.Value ? 1 : 0) : DBNull.Value);
            cmd.Parameters.AddWithValue("@Priority", (object?)priority ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Stage", (object?)stage ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@InternalNotes", (object?)internalNotes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@HandoffReason", (object?)handoffReason ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@MarkNotified", markNotified ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR ESTADO] No se pudo actualizar estado de '{customerNumber}': {ex.Message}");
        }
    }

    /// <summary>
    /// Lista las conversaciones pendientes de atención humana o con cotización solicitada.
    /// </summary>
    public async Task<List<PendingLeadInfo>> GetPendingHandoffLeadsAsync(int limit = 10)
    {
        var list = new List<PendingLeadInfo>();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT
                    c.CustomerNumber,
                    COALESCE(c.Name, c.CustomerNumber),
                    COALESCE(c.Stage, 'lead'),
                    COALESCE(s.Priority, 'normal'),
                    COALESCE(s.BotActive, 1),
                    COALESCE(c.UnreadCount, 0),
                    COALESCE(c.LastMessage, ''),
                    COALESCE(c.LastMessageAt, ''),
                    COALESCE(c.AssignedAdvisor, '')
                FROM Contacts c
                LEFT JOIN ConversationSettings s ON c.CustomerNumber = s.CustomerNumber
                WHERE COALESCE(c.Stage, 'lead') NOT IN ('won', 'lost')
                  AND (
                      COALESCE(s.BotActive, 1) = 0
                      OR c.Stage IN ('quote_requested', 'negotiation')
                      OR COALESCE(s.Priority, 'normal') IN ('high', 'urgent')
                  )
                ORDER BY COALESCE(s.BotActive, 1) ASC, c.LastMessageAt DESC
                LIMIT @Limit;
            """;
            cmd.Parameters.AddWithValue("@Limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new PendingLeadInfo(
                    CustomerNumber: reader.GetString(0),
                    Name: reader.GetString(1),
                    Stage: reader.GetString(2),
                    Priority: reader.GetString(3),
                    BotActive: reader.GetInt32(4) != 0,
                    UnreadCount: reader.GetInt32(5),
                    LastMessage: reader.GetString(6),
                    LastMessageAt: reader.GetString(7),
                    AssignedAdvisor: reader.GetString(8)
                ));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR LEADS] No se pudieron listar pendientes: {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Resuelve un número ingresado por la asesora (ej. 0991234567, 991234567 o 593991234567) al CustomerNumber almacenado.
    /// </summary>
    public async Task<string?> ResolveCustomerNumberAsync(string inputNumber)
    {
        var digits = new string((inputNumber ?? "").Where(char.IsDigit).ToArray());
        if (digits.Length < 8) return null;

        var candidates = new HashSet<string>(StringComparer.Ordinal) { digits };
        if (digits.StartsWith("0") && digits.Length == 10)
        {
            candidates.Add("593" + digits[1..]);
        }
        else if (digits.Length == 9 && digits.StartsWith("9"))
        {
            candidates.Add("593" + digits);
        }
        var tail9 = digits.Length >= 9 ? digits[^9..] : digits;

        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT CustomerNumber FROM (
                    SELECT CustomerNumber, LastMessageAt AS Ts FROM Contacts
                    UNION ALL
                    SELECT CustomerNumber, CreatedAt AS Ts FROM ChatHistory
                )
                WHERE CustomerNumber IN (@C1, @C2)
                   OR CustomerNumber LIKE '%' || @Tail
                ORDER BY Ts DESC
                LIMIT 1;
            """;
            var candList = candidates.ToList();
            cmd.Parameters.AddWithValue("@C1", candList[0]);
            cmd.Parameters.AddWithValue("@C2", candList.Count > 1 ? candList[1] : candList[0]);
            cmd.Parameters.AddWithValue("@Tail", tail9);
            var result = await cmd.ExecuteScalarAsync();
            if (result != null && result != DBNull.Value)
            {
                return Convert.ToString(result);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR RESOLVE NUMBER] {ex.Message}");
        }

        if (digits.StartsWith("0") && digits.Length == 10) return "593" + digits[1..];
        if (digits.Length == 9 && digits.StartsWith("9")) return "593" + digits;
        return digits;
    }

    /// <summary>
    /// Verifica si un CustomerNumber existe en la tabla Contacts.
    /// </summary>
    public async Task<bool> ContactExistsAsync(string customerNumber)
    {
        if (string.IsNullOrWhiteSpace(customerNumber)) return false;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM Contacts WHERE CustomerNumber = @Num LIMIT 1;";
            cmd.Parameters.AddWithValue("@Num", customerNumber);
            var obj = await cmd.ExecuteScalarAsync();
            return obj != null && obj != DBNull.Value;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO CONTACT EXISTS] {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Registra una cotización / proforma en SQLite y genera su número correlativo YYYYMM000001.
    /// </summary>
    public async Task<(int Id, string QuoteNumber)> CreateQuotationRecordAsync(
        string customerNumber,
        string customerName,
        string status,
        string itemsJson,
        double subtotal,
        double discount,
        double ivaAmount,
        double totalAmount,
        string paymentTerms,
        string deliveryNote,
        string? advisorName,
        string clientRuc,
        string clientCity,
        string clientAddress,
        string? customQuoteNumber = null,
        int validityDays = 7,
        int? parentQuoteId = null,
        int version = 1,
        string origin = "asesor",
        double ivaRate = 15.0,
        string actorType = "advisor",
        string? actorName = null,
        string? sessionId = null)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();

            var normalizedStatus = (status ?? "pendiente").Trim().ToLowerInvariant();
            if (normalizedStatus is not ("pendiente" or "aprobado" or "anulado"))
            {
                throw new InvalidOperationException($"Estado documental inválido: '{status}'.");
            }

            if (parentQuoteId.HasValue && parentQuoteId.Value > 0)
            {
                await using var parentChkCmd = connection.CreateCommand();
                parentChkCmd.Transaction = tx;
                parentChkCmd.CommandText = "SELECT Status, COALESCE(QuoteNumber, '') FROM Quotations WHERE Id = @ParentId LIMIT 1;";
                parentChkCmd.Parameters.AddWithValue("@ParentId", parentQuoteId.Value);
                await using var pReader = await parentChkCmd.ExecuteReaderAsync();
                if (!await pReader.ReadAsync())
                {
                    await tx.RollbackAsync();
                    throw new InvalidOperationException($"No existe la proforma padre (Id={parentQuoteId.Value}).");
                }
                var parentStatus = pReader.IsDBNull(0) ? "" : pReader.GetString(0);
                var parentNo = pReader.IsDBNull(1) ? parentQuoteId.Value.ToString() : pReader.GetString(1);
                if (!string.Equals(parentStatus, "aprobado", StringComparison.OrdinalIgnoreCase))
                {
                    await tx.RollbackAsync();
                    throw new InvalidOperationException($"Solo se pueden generar nuevas versiones desde una proforma en estado 'aprobado'. La proforma #{parentNo} está en estado '{parentStatus}'.");
                }
            }

            var prefix = DateTime.UtcNow.AddHours(-5).ToString("yyyyMM");
            var quoteNumber = customQuoteNumber;
            if (string.IsNullOrWhiteSpace(quoteNumber))
            {
                await using var nextCmd = connection.CreateCommand();
                nextCmd.Transaction = tx;
                nextCmd.CommandText = "SELECT COALESCE(MAX(Id), 0) + 1 FROM Quotations;";
                var nextSeq = Convert.ToInt64(await nextCmd.ExecuteScalarAsync() ?? 1);
                quoteNumber = $"{prefix}{nextSeq:D6}";
            }

            var safeValidityDays = Math.Clamp(validityDays, 1, 90);
            var safeVersion = Math.Max(1, version);
            var safeOrigin = string.Equals(origin, "sistema", StringComparison.OrdinalIgnoreCase) ? "sistema" : "asesor";
            var safeIvaRate = Math.Clamp(ivaRate, 0.0, 100.0);
            var pdfPath = $"proformas/Cotizacion_{quoteNumber}.pdf";
            var effectiveAdvisor = string.IsNullOrWhiteSpace(advisorName) ? null : advisorName.Trim();
            if (safeOrigin == "sistema" && normalizedStatus == "pendiente")
            {
                effectiveAdvisor = null;
            }

            await using var insCmd = connection.CreateCommand();
            insCmd.Transaction = tx;
            insCmd.CommandText = """
                INSERT INTO Quotations (
                    CustomerNumber, CustomerName, TotalAmount, Status, ItemsJson,
                    QuoteNumber, Subtotal, Discount, IvaAmount, PaymentTerms,
                    DeliveryNote, AdvisorName, PdfPath, ClientRuc, ClientCity, ClientAddress,
                    ValidityDays, ValidUntil, ParentQuoteId, Version, Origin, IvaRate, SessionId, CreatedAt, UpdatedAt
                )
                VALUES (
                    @CustomerNumber, @CustomerName, @TotalAmount, @Status, @ItemsJson,
                    @QuoteNumber, @Subtotal, @Discount, @IvaAmount, @PaymentTerms,
                    @DeliveryNote, @AdvisorName, @PdfPath, @ClientRuc, @ClientCity, @ClientAddress,
                    @ValidityDays, datetime('now', '+' || CAST(@ValidityDays AS TEXT) || ' days'), @ParentQuoteId, @Version, @Origin, @IvaRate, @SessionId, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP
                );
                SELECT last_insert_rowid();
            """;
            insCmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            insCmd.Parameters.AddWithValue("@CustomerName", customerName);
            insCmd.Parameters.AddWithValue("@TotalAmount", totalAmount);
            insCmd.Parameters.AddWithValue("@Status", normalizedStatus);
            insCmd.Parameters.AddWithValue("@ItemsJson", itemsJson);
            insCmd.Parameters.AddWithValue("@QuoteNumber", quoteNumber);
            insCmd.Parameters.AddWithValue("@Subtotal", subtotal);
            insCmd.Parameters.AddWithValue("@Discount", discount);
            insCmd.Parameters.AddWithValue("@IvaAmount", ivaAmount);
            insCmd.Parameters.AddWithValue("@PaymentTerms", paymentTerms);
            insCmd.Parameters.AddWithValue("@DeliveryNote", deliveryNote);
            insCmd.Parameters.AddWithValue("@AdvisorName", (object?)effectiveAdvisor ?? DBNull.Value);
            insCmd.Parameters.AddWithValue("@PdfPath", pdfPath);
            insCmd.Parameters.AddWithValue("@ClientRuc", clientRuc);
            insCmd.Parameters.AddWithValue("@ClientCity", clientCity);
            insCmd.Parameters.AddWithValue("@ClientAddress", clientAddress);
            insCmd.Parameters.AddWithValue("@ValidityDays", safeValidityDays);
            insCmd.Parameters.AddWithValue("@ParentQuoteId", parentQuoteId.HasValue ? parentQuoteId.Value : DBNull.Value);
            insCmd.Parameters.AddWithValue("@Version", safeVersion);
            insCmd.Parameters.AddWithValue("@Origin", safeOrigin);
            insCmd.Parameters.AddWithValue("@IvaRate", safeIvaRate);
            insCmd.Parameters.AddWithValue("@SessionId", (sessionId ?? string.Empty).Trim());

            var id = Convert.ToInt32(await insCmd.ExecuteScalarAsync() ?? 0);

            var resolvedActorType = safeOrigin == "sistema" && normalizedStatus == "pendiente"
                ? "ia"
                : NormalizeActorType(actorType);
            var resolvedActorName = resolvedActorType == "ia"
                ? "AgentePower IA"
                : (!string.IsNullOrWhiteSpace(actorName)
                    ? actorName.Trim()
                    : (!string.IsNullOrWhiteSpace(effectiveAdvisor) ? effectiveAdvisor : "Asesor comercial"));

            await RecordQuotationStatusChangeAsync(
                connection,
                tx,
                id,
                fromStatus: null,
                toStatus: normalizedStatus,
                actorType: resolvedActorType,
                actorName: resolvedActorName,
                reasonCode: null,
                reasonNote: parentQuoteId.HasValue ? $"Nueva versión v{safeVersion}" : null);

            if (parentQuoteId.HasValue && parentQuoteId.Value > 0 && normalizedStatus == "aprobado")
            {
                await using var supCmd = connection.CreateCommand();
                supCmd.Transaction = tx;
                supCmd.CommandText = """
                    UPDATE Quotations
                    SET Status = 'anulado',
                        ClosedAt = CURRENT_TIMESTAMP,
                        UpdatedAt = CURRENT_TIMESTAMP
                    WHERE Id = @ParentId
                      AND Status = 'aprobado';
                """;
                supCmd.Parameters.AddWithValue("@ParentId", parentQuoteId.Value);
                var supAffected = await supCmd.ExecuteNonQueryAsync();
                if (supAffected <= 0)
                {
                    await tx.RollbackAsync();
                    throw new InvalidOperationException("No se pudo reemplazar la proforma padre porque cambió de estado simultáneamente.");
                }

                await RecordQuotationStatusChangeAsync(
                    connection,
                    tx,
                    parentQuoteId.Value,
                    fromStatus: "aprobado",
                    toStatus: "anulado",
                    actorType: resolvedActorType,
                    actorName: resolvedActorName,
                    reasonCode: "superseded",
                    reasonNote: quoteNumber);
            }

            await tx.CommitAsync();
            return (id, quoteNumber);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR PROFORMA DB] No se pudo registrar cotización: {ex.Message}");
            var fallbackNo = DateTime.UtcNow.AddHours(-5).ToString("yyyyMMddHHmm");
            return (0, fallbackNo);
        }
    }

    /// <summary>
    /// Lista sesiones activas de bot donde el último mensaje fue de la IA y el cliente no ha respondido tras N minutos.
    /// Solo revisa actividad reciente (&lt;= 120 min) para no enviar recordatorios a chats antiguos.
    /// </summary>
    public async Task<List<string>> GetInactiveBotSessionsAsync(int inactivityMinutes, string? excludeNumber = null)
    {
        var list = new List<string>();
        if (inactivityMinutes <= 0) return list;

        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT ch.CustomerNumber
                FROM ChatHistory ch
                INNER JOIN (
                    SELECT CustomerNumber, MAX(Id) AS MaxId
                    FROM ChatHistory
                    GROUP BY CustomerNumber
                ) last ON last.MaxId = ch.Id
                LEFT JOIN ConversationSettings cs ON cs.CustomerNumber = ch.CustomerNumber
                LEFT JOIN Contacts c ON c.CustomerNumber = ch.CustomerNumber
                WHERE COALESCE(cs.BotActive, 1) = 1
                  AND COALESCE(cs.InactivityNudgeSent, 0) = 0
                  AND COALESCE(c.Stage, 'lead') NOT IN ('won', 'lost', 'negotiation')
                  AND COALESCE(cs.HandoffReason, '') NOT LIKE 'Proforma pendiente%'
                  AND NOT EXISTS (
                      SELECT 1
                      FROM Quotations q
                      WHERE q.CustomerNumber = ch.CustomerNumber
                        AND LOWER(COALESCE(q.Status, '')) = 'pendiente'
                  )
                  AND ch.Role = 'model'
                  AND ch.CreatedAt <= datetime('now', '-' || CAST(@MinMinutes AS TEXT) || ' minutes')
                  AND ch.CreatedAt >= datetime('now', '-120 minutes')
                  AND (@Exclude = '' OR ch.CustomerNumber <> @Exclude)
                  AND NOT EXISTS (
                      SELECT 1
                      FROM Advisors a
                      WHERE a.PhoneNumber = ch.CustomerNumber
                        AND COALESCE(a.IsActive, 1) = 1
                  );
            """;
            cmd.Parameters.AddWithValue("@MinMinutes", inactivityMinutes);
            cmd.Parameters.AddWithValue("@Exclude", (excludeNumber ?? string.Empty).Trim());
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(reader.GetString(0));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR INACTIVIDAD] No se pudieron consultar sesiones inactivas: {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Marca el recordatorio de inactividad como enviado para no repetirlo hasta que el cliente vuelva a escribir.
    /// </summary>
    public async Task MarkInactivityNudgeSentAsync(string customerNumber)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO ConversationSettings (CustomerNumber, BotActive, Priority, InactivityNudgeSent)
                VALUES (@Num, 1, 'normal', 1);

                UPDATE ConversationSettings
                SET InactivityNudgeSent = 1,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE CustomerNumber = @Num;
            """;
            cmd.Parameters.AddWithValue("@Num", customerNumber);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO INACTIVIDAD] No se pudo marcar nudge enviado para '{customerNumber}': {ex.Message}");
        }
    }

    /// <summary>
    /// Guarda mensajes de chat para la memoria conversacional y adjuntos multimedia para el CRM.
    /// </summary>
    public async Task SaveMessageAsync(
        string customerNumber,
        string role,
        string message,
        string? mediaUrl = null,
        string? mediaType = null)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ChatHistory (CustomerNumber, Role, Message, MediaUrl, MediaType)
                VALUES (@CustomerNumber, @Role, @Message, @MediaUrl, @MediaType);
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@Role", role);
            cmd.Parameters.AddWithValue("@Message", message);
            cmd.Parameters.AddWithValue("@MediaUrl", (object?)mediaUrl ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@MediaType", (object?)mediaType ?? DBNull.Value);
            cmd.Prepare();
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR DB] No se pudo guardar mensaje: {ex.Message}");
        }
    }

    /// <summary>
    /// Inicia una nueva sesión conversacional avanzando el puntero de corte sin borrar ChatHistory.
    /// </summary>
    public async Task<ConversationState> StartNewSessionAsync(string customerNumber, string reason = "manual")
    {
        var newSessionId = Guid.NewGuid().ToString("N")[..12];
        try
        {
            await using var connection = await OpenConnectionAsync();

            long maxId = 0;
            await using (var maxCmd = connection.CreateCommand())
            {
                maxCmd.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM ChatHistory WHERE CustomerNumber = @Num;";
                maxCmd.Parameters.AddWithValue("@Num", customerNumber);
                maxId = Convert.ToInt64(await maxCmd.ExecuteScalarAsync() ?? 0);
            }

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO Contacts (CustomerNumber, Name, Company, Channel, Stage, AssignedAdvisor, AssignedAdvisorId, DealValue, UnreadCount, LastMessageAt)
                VALUES (@Num, @DefaultName, '', 'whatsapp', 'lead', '', NULL, 0.0, 0, CURRENT_TIMESTAMP);

                INSERT OR IGNORE INTO ConversationSettings (CustomerNumber, BotActive, Priority, InactivityNudgeSent, ActiveSessionId, ContextResetAt, ContextResetAfterMessageId)
                VALUES (@Num, 1, 'normal', 0, @SessionId, CURRENT_TIMESTAMP, @MaxId);

                UPDATE ConversationSettings
                SET ActiveSessionId = @SessionId,
                    ContextResetAt = CURRENT_TIMESTAMP,
                    ContextResetAfterMessageId = @MaxId,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE CustomerNumber = @Num;
            """;
            cmd.Parameters.AddWithValue("@Num", customerNumber);
            cmd.Parameters.AddWithValue("@DefaultName", $"Cliente {customerNumber}");
            cmd.Parameters.AddWithValue("@SessionId", newSessionId);
            cmd.Parameters.AddWithValue("@MaxId", maxId);
            await cmd.ExecuteNonQueryAsync();

            Console.WriteLine($"[SESIÓN REINICIADA] Cliente: {customerNumber} | Sesión: {newSessionId} | Corte Id>{maxId} | Motivo: {reason}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR SESIÓN RESET] No se pudo reiniciar sesión para '{customerNumber}': {ex.Message}");
        }

        return await GetConversationStateAsync(customerNumber);
    }

    /// <summary>
    /// Asegura que el contacto tenga un ActiveSessionId asignado sin alterar el puntero de corte existente.
    /// </summary>
    public async Task<ConversationState> EnsureActiveSessionIdAsync(string customerNumber)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            var candidateId = Guid.NewGuid().ToString("N")[..12];
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT OR IGNORE INTO ConversationSettings (CustomerNumber, BotActive, Priority, InactivityNudgeSent, ActiveSessionId, ContextResetAfterMessageId)
                VALUES (@Num, 1, 'normal', 0, @SessionId, 0);

                UPDATE ConversationSettings
                SET ActiveSessionId = @SessionId,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE CustomerNumber = @Num
                  AND (ActiveSessionId IS NULL OR TRIM(ActiveSessionId) = '');
            """;
            cmd.Parameters.AddWithValue("@Num", customerNumber);
            cmd.Parameters.AddWithValue("@SessionId", candidateId);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO SESIÓN INIT] No se pudo asegurar ActiveSessionId para '{customerNumber}': {ex.Message}");
        }

        return await GetConversationStateAsync(customerNumber);
    }

    /// <summary>
    /// Recupera los últimos N mensajes para la ventana de contexto de memoria (opcionalmente acotada por Id).
    /// </summary>
    public async Task<List<ChatRecord>> GetRecentHistoryAsync(string customerNumber, int limit = 6, long? afterMessageId = null, long? beforeOrEqualMessageId = null)
    {
        var list = new List<ChatRecord>();
        try
        {
            await using var connection = await OpenConnectionAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT Role, Message, MediaUrl, MediaType FROM (
                    SELECT Id, Role, Message, MediaUrl, MediaType, CreatedAt
                    FROM ChatHistory
                    WHERE CustomerNumber = @CustomerNumber
                      AND (@AfterId IS NULL OR Id > @AfterId)
                      AND (@BeforeOrEqualId IS NULL OR Id <= @BeforeOrEqualId)
                    ORDER BY Id DESC
                    LIMIT @Limit
                ) sub
                ORDER BY Id ASC;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@AfterId", afterMessageId.HasValue ? afterMessageId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@BeforeOrEqualId", beforeOrEqualMessageId.HasValue ? beforeOrEqualMessageId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@Limit", limit);
            cmd.Prepare();

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new ChatRecord(
                    Role: reader.GetString(0),
                    Message: reader.GetString(1),
                    MediaUrl: reader.IsDBNull(2) ? null : reader.GetString(2),
                    MediaType: reader.IsDBNull(3) ? null : reader.GetString(3)
                ));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR DB] No se pudo consultar historial: {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Genera un UUID determinista seudonimizado por SHA-256 para cumplir con la LOPDP en telemetría y trazas.
    /// </summary>
    public static string GeneratePseudonymousUuid(string? customerNumber)
    {
        var digits = new string((customerNumber ?? string.Empty).Where(char.IsDigit).ToArray());
        if (string.IsNullOrWhiteSpace(digits)) digits = "anon";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"PowerElectriMK-LOPDP:{digits}"));
        var bytes16 = new byte[16];
        Array.Copy(hash, bytes16, 16);
        return new Guid(bytes16).ToString();
    }

    private static string? MaskPhoneForAnalytics(string? customerNumber)
    {
        if (string.IsNullOrWhiteSpace(customerNumber)) return null;
        var digits = new string(customerNumber.Where(char.IsDigit).ToArray());
        if (digits.Length < 4) return "****";
        return $"****{digits[^4..]}";
    }

    private static QuotationRecord ReadQuotationRecord(SqliteDataReader reader) => new(
        Id: reader.GetInt32(0),
        QuoteNumber: reader.GetString(1),
        CustomerNumber: reader.GetString(2),
        CustomerName: reader.GetString(3),
        Status: reader.GetString(4),
        ItemsJson: reader.GetString(5),
        Subtotal: reader.GetDouble(6),
        Discount: reader.GetDouble(7),
        IvaAmount: reader.GetDouble(8),
        TotalAmount: reader.GetDouble(9),
        PaymentTerms: reader.GetString(10),
        DeliveryNote: reader.GetString(11),
        AdvisorName: reader.IsDBNull(12) ? null : reader.GetString(12),
        ClientRuc: reader.GetString(13),
        ClientCity: reader.GetString(14),
        ClientAddress: reader.GetString(15),
        CreatedAt: reader.GetString(16),
        ValidityDays: reader.GetInt32(17),
        ValidUntil: reader.GetString(18),
        ParentQuoteId: reader.IsDBNull(19) ? null : reader.GetInt32(19),
        Version: reader.GetInt32(20),
        Origin: reader.IsDBNull(21) ? "asesor" : reader.GetString(21),
        IvaRate: reader.IsDBNull(22) ? 15.0 : reader.GetDouble(22),
        UpdatedAt: reader.IsDBNull(23) ? "" : reader.GetString(23),
        SessionId: reader.IsDBNull(24) ? "" : reader.GetString(24),
        SaleOutcome: reader.IsDBNull(25) ? null : reader.GetString(25)
    );

    private const string QuotationSelectColumns = """
        Id,
        COALESCE(QuoteNumber, ''),
        CustomerNumber,
        COALESCE(CustomerName, CustomerNumber),
        COALESCE(Status, 'pendiente'),
        COALESCE(ItemsJson, '[]'),
        COALESCE(Subtotal, 0),
        COALESCE(Discount, 0),
        COALESCE(IvaAmount, 0),
        TotalAmount,
        COALESCE(PaymentTerms, 'CONTADO'),
        COALESCE(DeliveryNote, ''),
        AdvisorName,
        COALESCE(ClientRuc, 'N/A'),
        COALESCE(ClientCity, 'GUAYAQUIL'),
        COALESCE(ClientAddress, 'N/A'),
        COALESCE(CreatedAt, ''),
        COALESCE(ValidityDays, 7),
        COALESCE(ValidUntil, ''),
        ParentQuoteId,
        COALESCE(Version, 1),
        COALESCE(Origin, 'asesor'),
        COALESCE(IvaRate, 15.0),
        COALESCE(UpdatedAt, CreatedAt, ''),
        COALESCE(SessionId, ''),
        NULLIF(TRIM(COALESCE(SaleOutcome, '')), '')
    """;

    /// <summary>
    /// Recupera una proforma por su código correlativo.
    /// </summary>
    public async Task<QuotationRecord?> GetQuotationByNumberAsync(string quoteNumber)
    {
        if (string.IsNullOrWhiteSpace(quoteNumber)) return null;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT {QuotationSelectColumns}
                FROM Quotations
                WHERE QuoteNumber = @QuoteNumber
                ORDER BY Id DESC
                LIMIT 1;
            """;
            cmd.Parameters.AddWithValue("@QuoteNumber", quoteNumber.Trim());
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                return ReadQuotationRecord(reader);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR PROFORMA GET] {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Lista las proformas pendientes de aprobación del asesor humano (global o por cliente).
    /// </summary>
    public async Task<List<QuotationRecord>> GetPendingApprovalQuotationsAsync(string? customerNumber = null, int limit = 20)
    {
        var list = new List<QuotationRecord>();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT {QuotationSelectColumns}
                FROM Quotations
                WHERE Status = 'pendiente'
                  AND (@CustomerNumber = '' OR CustomerNumber = @CustomerNumber)
                ORDER BY CreatedAt DESC, Id DESC
                LIMIT @Limit;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", (customerNumber ?? string.Empty).Trim());
            cmd.Parameters.AddWithValue("@Limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(ReadQuotationRecord(reader));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR PROFORMA PENDIENTES] {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Lista las proformas aprobadas que siguen vigentes (Status='aprobado' y no vencidas).
    /// </summary>
    public async Task<List<QuotationRecord>> GetActiveSentQuotationsAsync(string? customerNumber = null, int limit = 20)
    {
        var list = new List<QuotationRecord>();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT {QuotationSelectColumns}
                FROM Quotations
                WHERE Status = 'aprobado'
                  AND (ValidUntil IS NULL OR TRIM(ValidUntil) = '' OR (CASE WHEN length(trim(ValidUntil)) = 10 THEN trim(ValidUntil) ELSE date(ValidUntil, '-5 hours') END) >= date('now', '-5 hours'))
                  AND (@CustomerNumber = '' OR CustomerNumber = @CustomerNumber)
                ORDER BY CreatedAt DESC, Id DESC
                LIMIT @Limit;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", (customerNumber ?? string.Empty).Trim());
            cmd.Parameters.AddWithValue("@Limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(ReadQuotationRecord(reader));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR PROFORMAS VIGENTES] {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Transiciona atómicamente el estado de una proforma (ej. pendiente -> aprobado/anulado) y registra QuotationStatusHistory en la misma transacción.
    /// </summary>
    public async Task<bool> TryTransitionQuotationStatusAsync(
        string quoteNumber,
        string expectedStatus,
        string newStatus,
        double? subtotal = null,
        double? discount = null,
        double? ivaAmount = null,
        double? totalAmount = null,
        string? advisorName = null,
        string? deliveryNote = null,
        int? validityDays = null,
        string? lostReason = null,
        double? ivaRate = null,
        string actorType = "advisor",
        string? actorName = null,
        string? reasonCode = null,
        string? reasonNote = null)
    {
        if (string.IsNullOrWhiteSpace(quoteNumber)) return false;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();

            var cleanQuoteNo = quoteNumber.Trim();
            int quoteId;
            int? parentQuoteId;
            await using (var selCmd = connection.CreateCommand())
            {
                selCmd.Transaction = tx;
                selCmd.CommandText = """
                    SELECT Id, ParentQuoteId
                    FROM Quotations
                    WHERE QuoteNumber = @QuoteNumber
                      AND Status = @ExpectedStatus
                    ORDER BY Id DESC
                    LIMIT 1;
                """;
                selCmd.Parameters.AddWithValue("@QuoteNumber", cleanQuoteNo);
                selCmd.Parameters.AddWithValue("@ExpectedStatus", expectedStatus);
                await using var reader = await selCmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                {
                    await tx.RollbackAsync();
                    return false;
                }
                quoteId = reader.GetInt32(0);
                parentQuoteId = reader.IsDBNull(1) ? null : reader.GetInt32(1);
            }

            await using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE Quotations
                SET Status = @NewStatus,
                    Subtotal = COALESCE(@Subtotal, Subtotal),
                    Discount = COALESCE(@Discount, Discount),
                    IvaAmount = COALESCE(@IvaAmount, IvaAmount),
                    TotalAmount = COALESCE(@TotalAmount, TotalAmount),
                    IvaRate = COALESCE(@IvaRate, IvaRate),
                    AdvisorName = COALESCE(@AdvisorName, AdvisorName),
                    DeliveryNote = COALESCE(@DeliveryNote, DeliveryNote),
                    ValidityDays = COALESCE(@ValidityDays, ValidityDays),
                    LostReason = COALESCE(@LostReason, LostReason),
                    ValidUntil = CASE
                        WHEN @NewStatus = 'aprobado' THEN datetime('now', '+' || CAST(COALESCE(@ValidityDays, ValidityDays, 7) AS TEXT) || ' days')
                        ELSE ValidUntil
                    END,
                    ClosedAt = CASE
                        WHEN @NewStatus IN ('won', 'lost', 'anulado') THEN CURRENT_TIMESTAMP
                        ELSE ClosedAt
                    END,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE Id = @Id
                  AND Status = @ExpectedStatus;
            """;
            cmd.Parameters.AddWithValue("@Id", quoteId);
            cmd.Parameters.AddWithValue("@NewStatus", newStatus);
            cmd.Parameters.AddWithValue("@ExpectedStatus", expectedStatus);
            cmd.Parameters.AddWithValue("@Subtotal", subtotal.HasValue ? subtotal.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@Discount", discount.HasValue ? discount.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@IvaAmount", ivaAmount.HasValue ? ivaAmount.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@TotalAmount", totalAmount.HasValue ? totalAmount.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@IvaRate", ivaRate.HasValue ? Math.Clamp(ivaRate.Value, 0.0, 100.0) : DBNull.Value);
            cmd.Parameters.AddWithValue("@AdvisorName", string.IsNullOrWhiteSpace(advisorName) ? DBNull.Value : advisorName.Trim());
            cmd.Parameters.AddWithValue("@DeliveryNote", (object?)deliveryNote ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ValidityDays", validityDays.HasValue ? Math.Clamp(validityDays.Value, 1, 90) : DBNull.Value);
            cmd.Parameters.AddWithValue("@LostReason", string.IsNullOrWhiteSpace(lostReason) ? DBNull.Value : lostReason.Trim());
            var affected = await cmd.ExecuteNonQueryAsync();
            if (affected <= 0)
            {
                await tx.RollbackAsync();
                return false;
            }

            var resolvedActorType = NormalizeActorType(actorType);
            var resolvedActorName = !string.IsNullOrWhiteSpace(actorName)
                ? actorName.Trim()
                : (!string.IsNullOrWhiteSpace(advisorName) ? advisorName.Trim() : "Asesor comercial");

            await RecordQuotationStatusChangeAsync(
                connection,
                tx,
                quoteId,
                fromStatus: expectedStatus,
                toStatus: newStatus,
                actorType: resolvedActorType,
                actorName: resolvedActorName,
                reasonCode: reasonCode,
                reasonNote: reasonNote);

            if (string.Equals(newStatus, "aprobado", StringComparison.OrdinalIgnoreCase) &&
                parentQuoteId.HasValue &&
                parentQuoteId.Value > 0)
            {
                await using var supCmd = connection.CreateCommand();
                supCmd.Transaction = tx;
                supCmd.CommandText = """
                    UPDATE Quotations
                    SET Status = 'anulado',
                        ClosedAt = CURRENT_TIMESTAMP,
                        UpdatedAt = CURRENT_TIMESTAMP
                    WHERE Id = @ParentId
                      AND Status = 'aprobado';
                """;
                supCmd.Parameters.AddWithValue("@ParentId", parentQuoteId.Value);
                var supAffected = await supCmd.ExecuteNonQueryAsync();
                if (supAffected > 0)
                {
                    await RecordQuotationStatusChangeAsync(
                        connection,
                        tx,
                        parentQuoteId.Value,
                        fromStatus: "aprobado",
                        toStatus: "anulado",
                        actorType: resolvedActorType,
                        actorName: resolvedActorName,
                        reasonCode: "superseded",
                        reasonNote: cleanQuoteNo);
                }
            }

            await tx.CommitAsync();
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR PROFORMA TRANSITION] {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Anula una proforma en estado 'pendiente' o 'aprobado' y registra el evento en QuotationStatusHistory dentro de una transacción.
    /// </summary>
    public async Task<QuotationCancelStoreResult> CancelQuotationAsync(
        string quoteNumber,
        string reasonCode,
        string? reasonNote,
        string actorType,
        string actorName)
    {
        var cleanQuoteNo = (quoteNumber ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanQuoteNo))
        {
            return new QuotationCancelStoreResult(false, 400, "Número de proforma inválido.");
        }
        if (!IsValidCancelReasonCode(reasonCode))
        {
            return new QuotationCancelStoreResult(false, 400, $"Código de motivo inválido: '{reasonCode}'.");
        }

        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();

            int quoteId;
            string currentStatus;
            string customerNumber;
            await using (var selCmd = connection.CreateCommand())
            {
                selCmd.Transaction = tx;
                selCmd.CommandText = """
                    SELECT Id, COALESCE(Status, 'pendiente'), CustomerNumber
                    FROM Quotations
                    WHERE QuoteNumber = @QuoteNumber
                    ORDER BY Id DESC
                    LIMIT 1;
                """;
                selCmd.Parameters.AddWithValue("@QuoteNumber", cleanQuoteNo);
                await using var reader = await selCmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                {
                    await tx.RollbackAsync();
                    return new QuotationCancelStoreResult(false, 404, $"No encontré la proforma '{cleanQuoteNo}'.");
                }
                quoteId = reader.GetInt32(0);
                currentStatus = reader.GetString(1);
                customerNumber = reader.GetString(2);
            }

            if (string.Equals(currentStatus, "anulado", StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync();
                return new QuotationCancelStoreResult(false, 409, $"La proforma #{cleanQuoteNo} ya se encuentra en estado 'anulado'.", customerNumber, currentStatus);
            }
            if (!string.Equals(currentStatus, "pendiente", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(currentStatus, "aprobado", StringComparison.OrdinalIgnoreCase))
            {
                await tx.RollbackAsync();
                return new QuotationCancelStoreResult(false, 409, $"No se puede anular la proforma #{cleanQuoteNo} porque está en estado '{currentStatus}'.", customerNumber, currentStatus);
            }

            var cleanNote = string.IsNullOrWhiteSpace(reasonNote) ? null : reasonNote.Trim();
            await using var updCmd = connection.CreateCommand();
            updCmd.Transaction = tx;
            updCmd.CommandText = """
                UPDATE Quotations
                SET Status = 'anulado',
                    ClosedAt = CURRENT_TIMESTAMP,
                    LostReason = COALESCE(@ReasonNote, LostReason),
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE Id = @Id
                  AND Status = @ExpectedStatus;
            """;
            updCmd.Parameters.AddWithValue("@Id", quoteId);
            updCmd.Parameters.AddWithValue("@ExpectedStatus", currentStatus);
            updCmd.Parameters.AddWithValue("@ReasonNote", (object?)cleanNote ?? DBNull.Value);
            var affected = await updCmd.ExecuteNonQueryAsync();
            if (affected <= 0)
            {
                await tx.RollbackAsync();
                return new QuotationCancelStoreResult(false, 409, $"La proforma #{cleanQuoteNo} fue modificada simultáneamente.", customerNumber, currentStatus);
            }

            await RecordQuotationStatusChangeAsync(
                connection,
                tx,
                quoteId,
                fromStatus: currentStatus,
                toStatus: "anulado",
                actorType: NormalizeActorType(actorType),
                actorName: string.IsNullOrWhiteSpace(actorName) ? "Asesor comercial" : actorName.Trim(),
                reasonCode: reasonCode,
                reasonNote: cleanNote);

            await tx.CommitAsync();
            return new QuotationCancelStoreResult(true, 200, "OK", customerNumber, currentStatus);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR CANCEL QUOTATION] {ex.Message}");
            return new QuotationCancelStoreResult(false, 500, $"Error al anular la proforma: {ex.Message}");
        }
    }

    public async Task<List<QuotationStatusHistoryRecord>> GetQuotationStatusHistoryByNumberAsync(string quoteNumber)
    {
        var list = new List<QuotationStatusHistoryRecord>();
        if (string.IsNullOrWhiteSpace(quoteNumber)) return list;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT h.Id, h.QuotationId, h.FromStatus, h.ToStatus, h.ActorType, h.ActorName, h.ReasonCode, h.ReasonNote, h.CreatedAt
                FROM QuotationStatusHistory h
                INNER JOIN Quotations q ON q.Id = h.QuotationId
                WHERE q.QuoteNumber = @QuoteNumber
                ORDER BY h.CreatedAt DESC, h.Id DESC;
            """;
            cmd.Parameters.AddWithValue("@QuoteNumber", quoteNumber.Trim());
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new QuotationStatusHistoryRecord(
                    Id: reader.GetInt32(0),
                    QuotationId: reader.GetInt32(1),
                    FromStatus: reader.IsDBNull(2) ? null : reader.GetString(2),
                    ToStatus: reader.GetString(3),
                    ActorType: reader.GetString(4),
                    ActorName: reader.GetString(5),
                    ReasonCode: reader.IsDBNull(6) ? null : reader.GetString(6),
                    ReasonNote: reader.IsDBNull(7) ? null : reader.GetString(7),
                    CreatedAt: reader.GetString(8)
                ));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR QUOTATION HISTORY] {ex.Message}");
        }
        return list;
    }

    public async Task<Dictionary<int, QuotationStatusHistoryRecord>> GetLatestStatusHistoryMapAsync(IEnumerable<int> quotationIds)
    {
        var map = new Dictionary<int, QuotationStatusHistoryRecord>();
        var idList = quotationIds.Where(id => id > 0).Distinct().ToList();
        if (idList.Count == 0) return map;

        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            var paramNames = new List<string>(idList.Count);
            for (var i = 0; i < idList.Count; i++)
            {
                var pName = $"@Id{i}";
                paramNames.Add(pName);
                cmd.Parameters.AddWithValue(pName, idList[i]);
            }
            cmd.CommandText = $"""
                SELECT Id, QuotationId, FromStatus, ToStatus, ActorType, ActorName, ReasonCode, ReasonNote, CreatedAt
                FROM QuotationStatusHistory
                WHERE QuotationId IN ({string.Join(", ", paramNames)})
                ORDER BY CreatedAt DESC, Id DESC;
            """;
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var qId = reader.GetInt32(1);
                if (map.ContainsKey(qId)) continue;
                map[qId] = new QuotationStatusHistoryRecord(
                    Id: reader.GetInt32(0),
                    QuotationId: qId,
                    FromStatus: reader.IsDBNull(2) ? null : reader.GetString(2),
                    ToStatus: reader.GetString(3),
                    ActorType: reader.GetString(4),
                    ActorName: reader.GetString(5),
                    ReasonCode: reader.IsDBNull(6) ? null : reader.GetString(6),
                    ReasonNote: reader.IsDBNull(7) ? null : reader.GetString(7),
                    CreatedAt: reader.GetString(8)
                );
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR LATEST HISTORY MAP] {ex.Message}");
        }
        return map;
    }

    /// <summary>
    /// Actualiza in-place un borrador pendiente del sistema cuando el cliente aporta datos faltantes o modifica ítems en la conversación.
    /// </summary>
    public async Task<bool> UpdatePendingDraftAsync(
        int quotationId,
        string customerName,
        string clientRuc,
        string clientCity,
        string itemsJson,
        double subtotal,
        double discount,
        double ivaAmount,
        double totalAmount,
        string deliveryNote,
        double? ivaRate = null)
    {
        if (quotationId <= 0) return false;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE Quotations
                SET CustomerName = @CustomerName,
                    ClientRuc = @ClientRuc,
                    ClientCity = @ClientCity,
                    ItemsJson = @ItemsJson,
                    Subtotal = @Subtotal,
                    Discount = @Discount,
                    IvaAmount = @IvaAmount,
                    TotalAmount = @TotalAmount,
                    IvaRate = COALESCE(@IvaRate, IvaRate),
                    DeliveryNote = @DeliveryNote,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE Id = @Id
                  AND Status = 'pendiente';
            """;
            cmd.Parameters.AddWithValue("@Id", quotationId);
            cmd.Parameters.AddWithValue("@CustomerName", customerName);
            cmd.Parameters.AddWithValue("@ClientRuc", clientRuc);
            cmd.Parameters.AddWithValue("@ClientCity", clientCity);
            cmd.Parameters.AddWithValue("@ItemsJson", itemsJson);
            cmd.Parameters.AddWithValue("@Subtotal", subtotal);
            cmd.Parameters.AddWithValue("@Discount", discount);
            cmd.Parameters.AddWithValue("@IvaAmount", ivaAmount);
            cmd.Parameters.AddWithValue("@TotalAmount", totalAmount);
            cmd.Parameters.AddWithValue("@IvaRate", ivaRate.HasValue ? Math.Clamp(ivaRate.Value, 0.0, 100.0) : DBNull.Value);
            cmd.Parameters.AddWithValue("@DeliveryNote", deliveryNote);
            var affected = await cmd.ExecuteNonQueryAsync();
            return affected > 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR UPDATE PENDING DRAFT] {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Telemetría de Demanda (con seudonimización LOPDP): Registra de forma asíncrona la consulta de los productos y familias.
    /// </summary>
    public async Task RecordSearchTelemetryAsync(IEnumerable<ProductRecord> products, string queryTerm, string? customerNumber)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();

            var customerUuid = GeneratePseudonymousUuid(customerNumber);
            var maskedPhone = MaskPhoneForAnalytics(customerNumber);

            await using var updateCmd = connection.CreateCommand();
            updateCmd.Transaction = (SqliteTransaction)transaction;
            updateCmd.CommandText = """
                UPDATE ProductsCatalog 
                SET SearchCount = COALESCE(SearchCount, 0) + 1, 
                    LastQueriedAt = CURRENT_TIMESTAMP 
                WHERE Code = @Code;
            """;
            var codeParam = updateCmd.Parameters.Add("@Code", SqliteType.Text);
            updateCmd.Prepare();

            await using var insertCmd = connection.CreateCommand();
            insertCmd.Transaction = (SqliteTransaction)transaction;
            insertCmd.CommandText = """
                INSERT INTO ProductSearchAnalytics (ProductCode, Brand, Family, Series, QueryTerm, CustomerNumber, CustomerUuid)
                VALUES (@ProductCode, @Brand, @Family, @Series, @QueryTerm, @CustomerNumber, @CustomerUuid);
            """;
            insertCmd.Parameters.Add("@ProductCode", SqliteType.Text);
            insertCmd.Parameters.Add("@Brand", SqliteType.Text);
            insertCmd.Parameters.Add("@Family", SqliteType.Text);
            insertCmd.Parameters.Add("@Series", SqliteType.Text);
            insertCmd.Parameters.Add("@QueryTerm", SqliteType.Text);
            insertCmd.Parameters.Add("@CustomerNumber", SqliteType.Text);
            insertCmd.Parameters.Add("@CustomerUuid", SqliteType.Text);
            insertCmd.Prepare();

            foreach (var prod in products)
            {
                codeParam.Value = prod.Code;
                await updateCmd.ExecuteNonQueryAsync();

                insertCmd.Parameters["@ProductCode"].Value = prod.Code;
                insertCmd.Parameters["@Brand"].Value = prod.Brand;
                insertCmd.Parameters["@Family"].Value = prod.Family;
                insertCmd.Parameters["@Series"].Value = (object?)prod.Series ?? DBNull.Value;
                insertCmd.Parameters["@QueryTerm"].Value = queryTerm;
                insertCmd.Parameters["@CustomerNumber"].Value = (object?)maskedPhone ?? DBNull.Value;
                insertCmd.Parameters["@CustomerUuid"].Value = customerUuid;
                await insertCmd.ExecuteNonQueryAsync();
            }

            await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO TELEMETRÍA] Error no crítico al registrar demanda: {ex.Message}");
        }
    }

    /// <summary>
    /// Devuelve los productos más consultados / demandados por los clientes en WhatsApp.
    /// </summary>
    public async Task<List<Dictionary<string, object>>> GetTopDemandedProductsAsync(int limit = 10)
    {
        var list = new List<Dictionary<string, object>>();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT Code, Name, Brand, Family, Series, SearchCount, LastQueriedAt
                FROM ProductsCatalog
                WHERE SearchCount > 0
                ORDER BY SearchCount DESC, LastQueriedAt DESC
                LIMIT @Limit;
            """;
            cmd.Parameters.AddWithValue("@Limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new Dictionary<string, object>
                {
                    ["Code"] = reader.GetString(0),
                    ["Name"] = reader.GetString(1),
                    ["Brand"] = reader.GetString(2),
                    ["Family"] = reader.GetString(3),
                    ["Series"] = reader.IsDBNull(4) ? "" : reader.GetString(4),
                    ["SearchCount"] = reader.GetInt32(5),
                    ["LastQueriedAt"] = reader.IsDBNull(6) ? "" : reader.GetString(6)
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR ANALYTICS] {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Devuelve el resumen de demanda agregada por Marca.
    /// </summary>
    public async Task<List<Dictionary<string, object>>> GetBrandDemandSummaryAsync()
    {
        var list = new List<Dictionary<string, object>>();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT Brand, COUNT(*) AS TotalConsultas, COUNT(DISTINCT ProductCode) AS ProductosDistintos
                FROM ProductSearchAnalytics
                GROUP BY Brand
                ORDER BY TotalConsultas DESC;
            """;
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new Dictionary<string, object>
                {
                    ["Brand"] = reader.GetString(0),
                    ["TotalConsultas"] = reader.GetInt32(1),
                    ["ProductosDistintos"] = reader.GetInt32(2)
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR ANALYTICS BRANDS] {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Devuelve el resumen de demanda agregada por Familia de productos.
    /// </summary>
    public async Task<List<Dictionary<string, object>>> GetFamilyDemandSummaryAsync()
    {
        var list = new List<Dictionary<string, object>>();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT Family, COUNT(*) AS TotalConsultas
                FROM ProductSearchAnalytics
                GROUP BY Family
                ORDER BY TotalConsultas DESC;
            """;
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new Dictionary<string, object>
                {
                    ["Family"] = reader.GetString(0),
                    ["TotalConsultas"] = reader.GetInt32(1)
                });
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR ANALYTICS FAMILIES] {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Retorna el total de SKUs y SKUs con precio vigente en ProductsCatalog (usado en /health).
    /// </summary>
    public async Task<(long TotalSkus, long PricedSkus)> GetCatalogStatsAsync()
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*), SUM(CASE WHEN COALESCE(Price, 0) > 0 THEN 1 ELSE 0 END)
                FROM ProductsCatalog;
            """;
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                var total = reader.IsDBNull(0) ? 0L : reader.GetInt64(0);
                var priced = reader.IsDBNull(1) ? 0L : reader.GetInt64(1);
                return (total, priced);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO HEALTH CATALOG] {ex.Message}");
        }
        return (0, 0);
    }

    /// <summary>
    /// Actualiza el valor estimado/cotizado del negocio (DealValue) del cliente en Contacts.
    /// </summary>
    public async Task UpdateContactDealValueAsync(string customerNumber, double totalAmount)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE Contacts SET DealValue = @Val WHERE CustomerNumber = @Num;";
            cmd.Parameters.AddWithValue("@Val", totalAmount);
            cmd.Parameters.AddWithValue("@Num", customerNumber);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO DEAL VALUE] No se pudo actualizar DealValue para '{customerNumber}': {ex.Message}");
        }
    }

    /// <summary>
    /// Obtiene la proforma más reciente de un cliente (sin importar estado).
    /// </summary>
    public async Task<QuotationRecord?> GetLatestQuotationForCustomerAsync(string customerNumber)
    {
        var list = await GetRecentQuotationsForCustomerAsync(customerNumber, limit: 1);
        return list.FirstOrDefault();
    }

    /// <summary>
    /// Lista las últimas proformas asociadas a un cliente ordenadas de más reciente a más antigua.
    /// </summary>
    public async Task<List<QuotationRecord>> GetRecentQuotationsForCustomerAsync(string customerNumber, int limit = 5)
    {
        var list = new List<QuotationRecord>();
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT {QuotationSelectColumns}
                FROM Quotations
                WHERE CustomerNumber = @Num
                ORDER BY Id DESC
                LIMIT @Limit;
            """;
            cmd.Parameters.AddWithValue("@Num", customerNumber.Trim());
            cmd.Parameters.AddWithValue("@Limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(ReadQuotationRecord(reader));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR RECENT QUOTATIONS] {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Marca como 'anulado' (ReasonCode = 'expired') todas las proformas en estado 'aprobado' cuya vigencia ValidUntil ya expiró,
    /// registra el evento en QuotationStatusHistory dentro de la misma transacción y recalcula DealValue de los contactos afectados.
    /// </summary>
    public async Task<int> ExpireOverdueQuotationsAsync()
    {
        try
        {
            var expiredRows = new List<(int Id, string CustomerNumber)>();
            int affected = 0;
            await using (var connection = await OpenConnectionAsync())
            {
                await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();

                await using (var selCmd = connection.CreateCommand())
                {
                    selCmd.Transaction = tx;
                    selCmd.CommandText = """
                        SELECT Id, CustomerNumber
                        FROM Quotations
                        WHERE Status = 'aprobado'
                          AND (SaleOutcome IS NULL OR TRIM(SaleOutcome) = '')
                          AND ValidUntil IS NOT NULL
                          AND TRIM(ValidUntil) != ''
                          AND (CASE WHEN length(trim(ValidUntil)) = 10 THEN trim(ValidUntil) ELSE date(ValidUntil, '-5 hours') END) < date('now', '-5 hours');
                    """;
                    await using var reader = await selCmd.ExecuteReaderAsync();
                    while (await reader.ReadAsync())
                    {
                        var id = reader.GetInt32(0);
                        var num = reader.IsDBNull(1) ? "" : reader.GetString(1);
                        expiredRows.Add((id, num));
                    }
                }

                foreach (var (quoteId, _) in expiredRows)
                {
                    await using var updCmd = connection.CreateCommand();
                    updCmd.Transaction = tx;
                    updCmd.CommandText = """
                        UPDATE Quotations
                        SET Status = 'anulado',
                            ClosedAt = CURRENT_TIMESTAMP,
                            UpdatedAt = CURRENT_TIMESTAMP
                        WHERE Id = @Id
                          AND Status = 'aprobado'
                          AND (SaleOutcome IS NULL OR TRIM(SaleOutcome) = '');
                    """;
                    updCmd.Parameters.AddWithValue("@Id", quoteId);
                    var rowAffected = await updCmd.ExecuteNonQueryAsync();
                    if (rowAffected > 0)
                    {
                        affected += rowAffected;
                        await RecordQuotationStatusChangeAsync(
                            connection,
                            tx,
                            quoteId,
                            fromStatus: "aprobado",
                            toStatus: "anulado",
                            actorType: "system",
                            actorName: "Sistema automático",
                            reasonCode: "expired",
                            reasonNote: "Vigencia vencida automáticamente");
                    }
                }

                await tx.CommitAsync();
            }

            if (affected > 0)
            {
                foreach (var num in expiredRows.Select(r => r.CustomerNumber).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
                {
                    await RecalculateOpenDealValueAsync(num);
                    var remaining = await GetRecentQuotationsForCustomerAsync(num, limit: 8);
                    var hasActiveOpenQuote = remaining.Any(q =>
                        string.Equals(q.Status, "pendiente", StringComparison.OrdinalIgnoreCase) ||
                        (string.Equals(q.Status, "aprobado", StringComparison.OrdinalIgnoreCase) &&
                         string.IsNullOrWhiteSpace(q.SaleOutcome)));
                    if (!hasActiveOpenQuote)
                    {
                        await UpdateContactOutcomeAsync(num, "lead", dealValue: 0, lostReason: null);
                        await SetConversationStateAsync(num, priority: "normal", stage: "lead");
                        await StartNewSessionAsync(num, reason: "quote_expired");
                    }
                }
            }
            return affected;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO EXPIRE QUOTES] {ex.Message}");
            return 0;
        }
    }

    /// <summary>
    /// Recalcula DealValue en Contacts sumando solo proformas activas vigentes en estado 'aprobado'.
    /// </summary>
    public async Task<double> RecalculateOpenDealValueAsync(string customerNumber)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var sumCmd = connection.CreateCommand();
            sumCmd.CommandText = """
                SELECT COALESCE(SUM(TotalAmount), 0.0)
                FROM Quotations
                WHERE CustomerNumber = @Num
                  AND Status = 'aprobado'
                  AND (SaleOutcome IS NULL OR TRIM(SaleOutcome) = '')
                  AND (ValidUntil IS NULL OR TRIM(ValidUntil) = '' OR (CASE WHEN length(trim(ValidUntil)) = 10 THEN trim(ValidUntil) ELSE date(ValidUntil, '-5 hours') END) >= date('now', '-5 hours'));
            """;
            sumCmd.Parameters.AddWithValue("@Num", customerNumber);
            var sum = Convert.ToDouble(await sumCmd.ExecuteScalarAsync() ?? 0.0);

            await using var updCmd = connection.CreateCommand();
            updCmd.CommandText = """
                UPDATE Contacts
                SET DealValue = @Val
                WHERE CustomerNumber = @Num
                  AND Stage NOT IN ('won', 'lost');
            """;
            updCmd.Parameters.AddWithValue("@Val", Math.Round(sum, 2));
            updCmd.Parameters.AddWithValue("@Num", customerNumber);
            await updCmd.ExecuteNonQueryAsync();
            return sum;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO RECALC DEAL] {ex.Message}");
            return 0.0;
        }
    }

    /// <summary>
    /// Actualiza etapa, monto y cierre (ClosedAt / LostReason) de un contacto en el embudo.
    /// </summary>
    public async Task UpdateContactOutcomeAsync(string customerNumber, string stage, double? dealValue = null, string? lostReason = null)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            var isClosed = stage == "won" || stage == "lost";
            cmd.CommandText = $"""
                UPDATE Contacts
                SET Stage = @Stage,
                    DealValue = COALESCE(@DealValue, DealValue),
                    LostReason = {(stage == "lost" ? "COALESCE(@LostReason, LostReason)" : "NULL")},
                    ClosedAt = {(isClosed ? "CURRENT_TIMESTAMP" : "NULL")}
                WHERE CustomerNumber = @Num;
            """;
            cmd.Parameters.AddWithValue("@Num", customerNumber);
            cmd.Parameters.AddWithValue("@Stage", stage);
            cmd.Parameters.AddWithValue("@DealValue", dealValue.HasValue ? dealValue.Value : DBNull.Value);
            if (stage == "lost")
            {
                cmd.Parameters.AddWithValue("@LostReason", string.IsNullOrWhiteSpace(lostReason) ? DBNull.Value : lostReason.Trim());
            }
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR CONTACT OUTCOME] {ex.Message}");
        }
    }

    /// <summary>
    /// Avanza progresivamente la etapa abierta del cliente (lead -> technical_advice -> quote_requested -> negotiation) sin retroceder ni tocar won/lost.
    /// </summary>
    public async Task AdvanceStageIfEarlierAsync(string customerNumber, string targetStage)
    {
        static int StageRank(string s) => s switch
        {
            "lead" => 0,
            "technical_advice" => 1,
            "quote_requested" => 2,
            "negotiation" => 3,
            _ => -1
        };

        var targetRank = StageRank(targetStage);
        if (targetRank <= 0) return;

        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var getCmd = connection.CreateCommand();
            getCmd.CommandText = "SELECT COALESCE(Stage, 'lead') FROM Contacts WHERE CustomerNumber = @Num LIMIT 1;";
            getCmd.Parameters.AddWithValue("@Num", customerNumber);
            var currentObj = await getCmd.ExecuteScalarAsync();
            if (currentObj == null || currentObj == DBNull.Value) return;

            var currentStage = currentObj.ToString() ?? "lead";
            var currentRank = StageRank(currentStage);
            if (currentRank < 0 || currentRank >= targetRank) return;

            await using var updCmd = connection.CreateCommand();
            updCmd.CommandText = "UPDATE Contacts SET Stage = @Target WHERE CustomerNumber = @Num;";
            updCmd.Parameters.AddWithValue("@Target", targetStage);
            updCmd.Parameters.AddWithValue("@Num", customerNumber);
            await updCmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO ADVANCE STAGE] {ex.Message}");
        }
    }

    /// <summary>
    /// Obtiene la fecha UTC del último mensaje enviado por el cliente para evaluar la ventana de 24h de Meta WhatsApp.
    /// </summary>
    public async Task<DateTime?> GetLastCustomerMessageAtAsync(string customerNumber)
    {
        if (string.IsNullOrWhiteSpace(customerNumber)) return null;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT MAX(CreatedAt)
                FROM ChatHistory
                WHERE CustomerNumber = @Num AND Role = 'user';
            """;
            cmd.Parameters.AddWithValue("@Num", customerNumber);
            var obj = await cmd.ExecuteScalarAsync();
            if (obj == null || obj == DBNull.Value) return null;
            if (DateTime.TryParse(obj.ToString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dt))
            {
                return dt;
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO LAST USER MSG] {ex.Message}");
        }
        return null;
    }

    /// <summary>
    /// Verifica si un número de WhatsApp corresponde a un asesor/supervisor autorizado y retorna su perfil y límites.
    /// </summary>
    public async Task<AdvisorProfile?> GetAuthorizedAdvisorAsync(string phoneNumber)
    {
        var norm = AgentOptions.NormalizeEcuadorPhone(phoneNumber);
        if (string.IsNullOrWhiteSpace(norm)) return null;

        var supervisors = AgentOptions.ParsePhoneSet(Environment.GetEnvironmentVariable("SUPERVISOR_WHATSAPP_NUMBERS"));
        var extraAdvisors = AgentOptions.ParsePhoneSet(Environment.GetEnvironmentVariable("ADDITIONAL_ADVISOR_NUMBERS"));
        var primaryAdv = AgentOptions.NormalizeEcuadorPhone(Environment.GetEnvironmentVariable("ADVISOR_WHATSAPP_NUMBER") ?? "");
        var advMax = double.TryParse(Environment.GetEnvironmentVariable("ADVISOR_MAX_DISCOUNT_PCT"), NumberStyles.Any, CultureInfo.InvariantCulture, out var pAdv) && pAdv >= 0
            ? Math.Clamp(pAdv, 0, 50)
            : 20.0;
        var supMax = double.TryParse(Environment.GetEnvironmentVariable("SUPERVISOR_MAX_DISCOUNT_PCT"), NumberStyles.Any, CultureInfo.InvariantCulture, out var pSup) && pSup >= 0
            ? Math.Clamp(pSup, 0, 80)
            : 50.0;

        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT PhoneNumber, Name, COALESCE(Role, 'advisor'), COALESCE(MaxDiscountPercent, 20.0), COALESCE(IsActive, 1)
                FROM Advisors
                WHERE PhoneNumber = @Phone
                LIMIT 1;
            """;
            cmd.Parameters.AddWithValue("@Phone", norm);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                var isActive = reader.GetInt32(4) != 0;
                if (!isActive) return null;

                var dbRole = reader.GetString(2);
                var dbMax = reader.GetDouble(3);
                if (supervisors.Contains(norm) && !string.Equals(dbRole, "supervisor", StringComparison.OrdinalIgnoreCase))
                {
                    dbRole = "supervisor";
                    dbMax = Math.Max(dbMax, supMax);
                }
                return new AdvisorProfile(
                    PhoneNumber: reader.GetString(0),
                    Name: reader.GetString(1),
                    Role: dbRole,
                    MaxDiscountPercent: dbMax,
                    IsActive: true);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO GET ADVISOR] {ex.Message}");
        }

        if (supervisors.Contains(norm))
        {
            return new AdvisorProfile(norm, norm == primaryAdv ? "Kely Pacalla" : $"Supervisor {norm[^4..]}", "supervisor", supMax, true);
        }
        if (norm == primaryAdv || extraAdvisors.Contains(norm))
        {
            return new AdvisorProfile(norm, norm == primaryAdv ? "Kely Pacalla" : $"Asesor {norm[^4..]}", "advisor", advMax, true);
        }
        return null;
    }

    /// <summary>
    /// Lista todos los asesores/supervisores activos en SQLite con número WhatsApp configurado,
    /// priorizando supervisores y deduplicando por teléfono normalizado.
    /// </summary>
    public async Task<List<AdvisorProfile>> GetActiveAdvisorsAsync()
    {
        var result = new List<AdvisorProfile>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT PhoneNumber, Name, COALESCE(Role, 'advisor'), COALESCE(MaxDiscountPercent, 20.0), COALESCE(IsActive, 1)
                FROM Advisors
                WHERE COALESCE(IsActive, 1) = 1
                  AND COALESCE(TRIM(PhoneNumber), '') != ''
                ORDER BY CASE WHEN LOWER(COALESCE(Role, '')) = 'supervisor' THEN 0 ELSE 1 END, CreatedAt ASC;
            """;
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var norm = AgentOptions.NormalizeEcuadorPhone(reader.GetString(0));
                if (string.IsNullOrWhiteSpace(norm) || !seen.Add(norm)) continue;

                result.Add(new AdvisorProfile(
                    PhoneNumber: norm,
                    Name: reader.GetString(1),
                    Role: reader.GetString(2),
                    MaxDiscountPercent: reader.GetDouble(3),
                    IsActive: true));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO GET ACTIVE ADVISORS] {ex.Message}");
        }
        return result;
    }

    /// <summary>
    /// Resuelve dinámicamente los números WhatsApp que deben recibir alertas según jerarquía RBAC:
    /// - Si el cliente tiene un asesor asignado activo con teléfono: notifica SOLO al asesor asignado (la gerente conserva visibilidad en CRM).
    /// - Si el cliente está sin asignar (o el asignado no tiene teléfono activo): notifica SOLO a supervisores activos (gerente), nunca a asesores.
    /// - Solo cae al env ADVISOR_WHATSAPP_NUMBER si no hay destinatarios activos en BD.
    /// </summary>
    public async Task<List<string>> ResolveAlertRecipientsAsync(string? assignedAdvisorName = null)
    {
        var activeAdvisors = await GetActiveAdvisorsAsync();
        var supervisors = activeAdvisors
            .Where(a => string.Equals(a.Role.Trim(), "supervisor", StringComparison.OrdinalIgnoreCase))
            .Select(a => a.PhoneNumber)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var targetName = (assignedAdvisorName ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(targetName) && activeAdvisors.Count > 0)
        {
            var matched = activeAdvisors
                .Where(a => string.Equals(a.Name.Trim(), targetName, StringComparison.OrdinalIgnoreCase))
                .Select(a => a.PhoneNumber)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (matched.Count > 0)
            {
                return matched;
            }
        }

        if (supervisors.Count > 0)
        {
            return supervisors;
        }

        var fallback = AgentOptions.NormalizeEcuadorPhone(Environment.GetEnvironmentVariable("ADVISOR_WHATSAPP_NUMBER") ?? "");
        return string.IsNullOrWhiteSpace(fallback) ? new List<string>() : new List<string> { fallback };
    }

    /// <summary>
    /// Inserta una notificación in-app en CrmNotifications para un usuario específico o todos los usuarios activos de un rol.
    /// </summary>
    public async Task CreateInAppNotificationAsync(
        int? recipientUserId,
        string? recipientRole,
        string type,
        string customerNumber,
        string title,
        string body,
        string? payloadJson = null)
    {
        try
        {
            var recipients = new List<int>();
            await using var connection = await OpenConnectionAsync();

            if (recipientUserId.HasValue && recipientUserId.Value > 0)
            {
                recipients.Add(recipientUserId.Value);
            }
            else if (!string.IsNullOrWhiteSpace(recipientRole))
            {
                await using var roleCmd = connection.CreateCommand();
                roleCmd.CommandText = "SELECT Id FROM CrmUsers WHERE IsActive = 1 AND LOWER(Role) = LOWER(@Role);";
                roleCmd.Parameters.AddWithValue("@Role", recipientRole.Trim());
                await using var reader = await roleCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    recipients.Add(reader.GetInt32(0));
                }
            }

            if (recipients.Count == 0) return;

            var safeTitle = title.Length > 140 ? title[..137] + "..." : title;
            var safeBody = body.Length > 400 ? body[..397] + "..." : body;
            var safePayload = string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson;

            foreach (var uid in recipients.Distinct())
            {
                if (string.Equals(type, "pending_quotation", StringComparison.OrdinalIgnoreCase))
                {
                    await using var findCmd = connection.CreateCommand();
                    findCmd.CommandText = """
                        SELECT Id FROM CrmNotifications
                        WHERE RecipientUserId = @RecipientUserId
                          AND Type = @Type
                          AND CustomerNumber = @CustomerNumber
                          AND Title = @Title
                          AND IsRead = 0
                          AND CreatedAt >= datetime('now', '-30 minutes')
                        ORDER BY Id DESC
                        LIMIT 1;
                    """;
                    findCmd.Parameters.AddWithValue("@RecipientUserId", uid);
                    findCmd.Parameters.AddWithValue("@Type", type);
                    findCmd.Parameters.AddWithValue("@CustomerNumber", customerNumber ?? string.Empty);
                    findCmd.Parameters.AddWithValue("@Title", safeTitle);
                    var existingId = await findCmd.ExecuteScalarAsync();
                    if (existingId != null && existingId != DBNull.Value)
                    {
                        await using var updCmd = connection.CreateCommand();
                        updCmd.CommandText = """
                            UPDATE CrmNotifications
                            SET Body = @Body,
                                PayloadJson = @PayloadJson,
                                CreatedAt = CURRENT_TIMESTAMP
                            WHERE Id = @Id;
                        """;
                        updCmd.Parameters.AddWithValue("@Id", Convert.ToInt64(existingId));
                        updCmd.Parameters.AddWithValue("@Body", safeBody);
                        updCmd.Parameters.AddWithValue("@PayloadJson", safePayload);
                        await updCmd.ExecuteNonQueryAsync();
                        continue;
                    }
                }

                await using var insCmd = connection.CreateCommand();
                insCmd.CommandText = """
                    INSERT INTO CrmNotifications (RecipientUserId, Type, CustomerNumber, Title, Body, PayloadJson)
                    VALUES (@RecipientUserId, @Type, @CustomerNumber, @Title, @Body, @PayloadJson);
                """;
                insCmd.Parameters.AddWithValue("@RecipientUserId", uid);
                insCmd.Parameters.AddWithValue("@Type", type);
                insCmd.Parameters.AddWithValue("@CustomerNumber", customerNumber ?? string.Empty);
                insCmd.Parameters.AddWithValue("@Title", safeTitle);
                insCmd.Parameters.AddWithValue("@Body", safeBody);
                insCmd.Parameters.AddWithValue("@PayloadJson", safePayload);
                await insCmd.ExecuteNonQueryAsync();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO NOTIFICACION IN-APP] {ex.Message}");
        }
    }

    /// <summary>
    /// Registra cada ejecución de comando rápido en la tabla CommandAuditLog para trazabilidad y control comercial.
    /// </summary>
    public async Task RecordCommandAuditAsync(
        string advisorPhone,
        string advisorName,
        string advisorRole,
        string command,
        string rawText,
        string? targetCustomer,
        string? quoteNumber,
        bool success,
        string resultSummary)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO CommandAuditLog
                (AdvisorPhone, AdvisorName, AdvisorRole, Command, RawText, TargetCustomer, QuoteNumber, Success, ResultSummary)
                VALUES (@Phone, @Name, @Role, @Cmd, @Raw, @Target, @Quote, @Success, @Summary);
            """;
            cmd.Parameters.AddWithValue("@Phone", advisorPhone);
            cmd.Parameters.AddWithValue("@Name", advisorName);
            cmd.Parameters.AddWithValue("@Role", advisorRole);
            cmd.Parameters.AddWithValue("@Cmd", command);
            cmd.Parameters.AddWithValue("@Raw", rawText.Length > 400 ? rawText[..400] : rawText);
            cmd.Parameters.AddWithValue("@Target", (object?)targetCustomer ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Quote", (object?)quoteNumber ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Success", success ? 1 : 0);
            cmd.Parameters.AddWithValue("@Summary", resultSummary.Length > 400 ? resultSummary[..400] : resultSummary);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[AVISO AUDIT LOG] {ex.Message}");
        }
    }
}
