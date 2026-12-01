using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentePower;

public record ChatRecord(string Role, string Message);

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
    string AdvisorName,
    string ClientRuc,
    string ClientCity,
    string ClientAddress,
    string CreatedAt
);

public record ConversationState(
    string CustomerNumber,
    bool BotActive,
    string Priority,
    string Stage,
    string Name,
    string? InternalNotes,
    string? HandoffReason,
    DateTime? LastNotifiedAt
);

public record PendingLeadInfo(
    string CustomerNumber,
    string Name,
    string Stage,
    string Priority,
    bool BotActive,
    int UnreadCount,
    string LastMessage,
    string LastMessageAt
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

public class DatabaseService
{
    private readonly string _connectionString;

    public DatabaseService(string? dbPath = null)
    {
        var path = dbPath ?? Path.Combine(AppContext.BaseDirectory, "agente_ventas.db");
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
            CREATE INDEX IF NOT EXISTS idx_products_series ON ProductsCatalog (Series);
            CREATE INDEX IF NOT EXISTS idx_products_code ON ProductsCatalog (Code);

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
                AssignedAdvisor TEXT DEFAULT 'Ing. Kely Pacalla',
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
            "ALTER TABLE ProductSearchAnalytics ADD COLUMN CustomerUuid TEXT;"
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

        using var quoteSchemaCmd = connection.CreateCommand();
        quoteSchemaCmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Quotations (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                CustomerNumber TEXT NOT NULL,
                CustomerName TEXT,
                TotalAmount REAL NOT NULL,
                Status TEXT DEFAULT 'draft',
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
                CreatedAt DATETIME DEFAULT CURRENT_TIMESTAMP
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
            "ALTER TABLE Quotations ADD COLUMN ClientAddress TEXT;"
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
                WHERE UPPER(Code) = @Code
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
    /// Busca producto por código exacto con respaldo quitando prefijo PEMK-.
    /// </summary>
    public async Task<ProductRecord?> GetProductByCodeAsync(string code)
    {
        var hit = await GetProductByExactCodeAsync(code);
        if (hit != null) return hit;

        var clean = (code ?? "").Trim().ToUpperInvariant();
        if (clean.StartsWith("PEMK-") && clean.Length > 5)
        {
            return await GetProductByExactCodeAsync(clean[5..]);
        }
        return null;
    }

    private static readonly HashSet<string> SearchStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "hola", "buenos", "buenas", "dias", "tardes", "noches", "saludos", "estimado", "estimados",
        "amigo", "amigos", "por", "favor", "tiene", "tienen", "tendran", "necesito", "busco", "requiero",
        "quisiera", "cotizar", "cotizacion", "proforma", "dame", "quiero", "solo", "nada", "metros", "unidades",
        "precio", "costo", "para", "como", "esta", "estas", "este", "estos", "unas", "unos", "una", "uno",
        "que", "con", "del", "los", "las", "les", "mas", "menos", "hay", "stock", "hazme", "hasme"
    };

    private static readonly Dictionary<string, string[]> SearchSynonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        { "breaker", ["interruptor", "termomagnetico", "disyuntor", "compact", "easy9", "acti9", "5sl", "3va", "mdw", "mdwp", "mdws", "mdwh", "dwp"] },
        { "breakers", ["interruptor", "termomagnetico", "disyuntor", "compact", "easy9", "acti9", "5sl", "3va", "mdw", "mdwp", "mdws", "mdwh", "dwp"] },
        { "disyuntor", ["interruptor", "termomagnetico", "breaker", "5sl", "acti9", "easy9", "3va", "mdwp", "mdws", "mdwh", "dwp", "140g", "140m", "1489", "allen-bradley"] },
        { "disyuntores", ["interruptor", "termomagnetico", "breaker", "5sl", "acti9", "easy9", "3va", "mdwp", "mdws", "mdwh", "dwp"] },
        { "taco", ["interruptor", "termomagnetico", "easy9", "acti9", "5sl", "mdwp", "mdws"] },
        { "tacos", ["interruptor", "termomagnetico", "easy9", "acti9", "5sl", "mdwp", "mdws"] },
        { "trifasico", ["3P", "tripolar", "trifasica"] },
        { "bipolar", ["2P", "bifasico", "bifasica"] },
        { "monofasico", ["1P", "unipolar", "monofasica"] },
        { "boton", ["pulsador", "harmony", "3su1", "sirius", "csw"] },
        { "botones", ["pulsador", "harmony", "3su1", "sirius", "csw"] },
        { "seta", ["emergencia", "hongo", "xb4bs542", "3su1", "csw"] },
        { "150a", ["160A", "150", "160", "LV430630", "LV426105", "3VA1116", "3VA2216", "DWP"] },
        { "150", ["160A", "160", "150A", "LV430630", "LV426105", "3VA1116", "3VA2216", "DWP"] },
        { "guardamotor", ["gv2", "gv2me", "3rv", "3rv20", "tesys", "sirius", "ms116", "mpw", "mpw18", "mpw40", "mpw80", "mpw100", "140m", "140mg", "allen-bradley"] },
        { "guardamotores", ["gv2", "gv2me", "3rv", "3rv20", "tesys", "sirius", "ms116", "mpw", "mpw18", "mpw40", "mpw80", "mpw100"] },
        { "contactor", ["tesys", "lc1d", "lc1k", "3rt", "3rt20", "sirius", "af09", "cwb", "cwm", "cwc0", "cwmc", "100-c", "100-k", "100-d", "allen-bradley"] },
        { "contactores", ["tesys", "lc1d", "lc1k", "3rt", "3rt20", "sirius", "af09", "cwb", "cwm", "cwc0", "cwmc"] },
        { "motor", ["contactor", "guardamotor", "tesys", "sirius", "lc1d", "3rt20", "gv2", "3rv20", "cwb", "mpw"] },
        { "motores", ["contactor", "guardamotor", "tesys", "sirius", "lc1d", "3rt20", "gv2", "3rv20", "cwb", "mpw"] },
        { "variador", ["altivar", "atv", "atv12", "atv320", "sinamics", "v20", "g120", "cfw", "cfw100", "cfw300", "cfw500", "cfw700", "cfw11", "powerflex", "22f", "25a", "25b", "allen-bradley"] },
        { "variadores", ["altivar", "atv", "atv12", "atv320", "sinamics", "v20", "g120", "cfw", "cfw100", "cfw300", "cfw500", "cfw700", "cfw11"] },
        { "inversor", ["variador", "cfw", "cfw500", "cfw300", "atv", "sinamics"] },
        { "vfd", ["variador", "cfw", "cfw500", "cfw300", "atv", "sinamics", "belden", "29500", "29501", "cable"] },
        { "plc", ["logo", "simatic", "s7-1200", "zelio", "modicon", "micro800", "micro810", "micro820", "micro830", "micro850", "2080", "allen-bradley"] },
        { "automata", ["logo", "simatic", "s7-1200", "zelio", "modicon"] },
        { "rele", ["lrd", "rxm", "3ru", "3ru21", "3rp", "3ug", "harmony", "sirius", "rw27", "rw67", "rw117", "700-hk", "700-hc", "440r", "allen-bradley"] },
        { "reles", ["lrd", "rxm", "3ru", "3ru21", "3rp", "3ug", "harmony", "sirius", "rw27", "rw67", "rw117"] },
        { "fuente", ["sitop", "abl", "psu100c", "psu8200", "protop", "pss24w", "pss", "1606", "1606-xle", "1606-xlp", "allen-bradley"] },
        { "fuentes", ["sitop", "abl", "psu100c", "psu8200", "protop", "pss24w", "pss"] },
        { "arrancador", ["3rw", "3rw30", "3rw40", "3rw52", "ats", "altistart", "ssw", "ssw05", "ssw07", "ssw900"] },
        { "arrancadores", ["3rw", "3rw30", "3rw40", "3rw52", "ats", "altistart", "ssw", "ssw05", "ssw07", "ssw900"] },
        { "softstarter", ["arrancador", "ssw", "ssw07", "ssw05", "ssw900", "3rw"] },
        { "dps", ["supresor", "transitorios", "spw", "spw03", "spw13", "ovr", "acti9"] },
        { "supresor", ["dps", "transitorios", "spw", "spw03", "spw13", "ovr", "spikeshield", "hbl8p132s", "hbl3p132s"] },
        { "transitorios", ["dps", "supresor", "spw", "spw03", "spw13", "ovr"] },
        { "camara", ["cctv", "camaras", "wcam", "dvr", "nvr"] },
        { "camaras", ["cctv", "camara", "wcam", "dvr", "nvr"] },
        { "cctv", ["camara", "camaras", "wcam", "dvr", "nvr"] },
        { "dvr", ["cctv", "camara", "wcam", "nvr"] },
        { "nvr", ["cctv", "camara", "wcam", "dvr"] },
        { "diferencial", ["idr", "rccb", "rdws", "rdwh", "acti9", "5sv"] },
        { "idr", ["diferencial", "rccb", "rdws", "rdwh"] },
        { "gabinete", ["tablero", "cuadro", "envolvente", "qdw", "qdw02", "rack", "belden"] },
        { "tablero", ["gabinete", "cuadro", "envolvente", "qdw", "qdw02"] },

        // Instrumentación, Medida y Calibración (Fluke)
        { "multimetro", ["fluke", "tester", "87v", "179", "117", "115", "289", "287", "283fc", "3000fc", "87v-max"] },
        { "multimetros", ["fluke", "tester", "87v", "179", "117", "115", "289", "287", "283fc", "3000fc"] },
        { "tester", ["multimetro", "fluke", "87v", "179", "117", "t6", "t5"] },
        { "testers", ["multimetro", "fluke", "87v", "179", "117", "t6", "t5"] },
        { "pinza", ["amperimetrica", "fluke", "376fc", "323", "325", "378fc", "377fc", "381", "393fc", "iflex"] },
        { "pinzas", ["amperimetrica", "fluke", "376fc", "323", "325", "378fc", "377fc", "381", "393fc", "iflex"] },
        { "amperimetrica", ["pinza", "fluke", "376fc", "323", "325", "378fc", "377fc", "381", "393fc"] },
        { "amperimetricas", ["pinza", "fluke", "376fc", "323", "325", "378fc", "377fc", "381", "393fc"] },
        { "megohmetro", ["aislamiento", "1587fc", "1507", "1503", "1550c", "1555", "fluke"] },
        { "megohmetros", ["aislamiento", "1587fc", "1507", "1503", "1550c", "1555", "fluke"] },
        { "aislamiento", ["megohmetro", "1587fc", "1507", "1503", "1550c", "1555", "fluke"] },
        { "termografia", ["infrarroja", "ti401", "ti480", "tis60", "pti120", "camara", "fluke"] },
        { "termografica", ["termografia", "ti401", "ti480", "tis60", "pti120", "fluke"] },
        { "termograficas", ["termografia", "ti401", "ti480", "tis60", "pti120", "fluke"] },
        { "termocamera", ["termografia", "ti401", "ti480", "tis60", "pti120", "fluke"] },
        { "infrarrojo", ["termometro", "62-max", "termografia", "fluke"] },
        { "infrarrojos", ["termometro", "62-max", "termografia", "fluke"] },
        { "acustica", ["fugas", "ii900", "ii910", "ultrasonido", "fluke"] },
        { "acusticas", ["fugas", "ii900", "ii910", "ultrasonido", "fluke"] },
        { "calidad", ["energia", "armonicos", "435-ii", "438-ii", "1777", "1736", "1748", "fluke"] },
        { "analizador", ["calidad", "redes", "baterias", "435-ii", "1777", "bt521", "mda-550", "fluke"] },
        { "analizadores", ["calidad", "redes", "baterias", "435-ii", "1777", "bt521", "mda-550", "fluke"] },
        { "calibrador", ["procesos", "lazo", "789", "787b", "771", "773", "754", "725", "712b", "714b", "fluke"] },
        { "calibradores", ["procesos", "lazo", "789", "787b", "771", "773", "754", "725", "712b", "714b", "fluke"] },
        { "lazo", ["calibrador", "789", "787b", "771", "773", "705", "707", "709h", "miliamperios", "fluke"] },
        { "miliamperios", ["lazo", "771", "773", "789", "fluke"] },
        { "hart", ["comunicador", "754", "709h", "789", "calibrador", "fluke"] },
        { "telurometro", ["tierra", "puesta", "1630-2fc", "1625-2", "1623-2", "1664fc", "fluke"] },
        { "telurometros", ["tierra", "puesta", "1630-2fc", "1625-2", "1623-2", "1664fc", "fluke"] },
        { "tierra", ["telurometro", "1630-2fc", "1625-2", "1664fc", "fluke", "gc4g4", "gc5g5", "gc207", "hubbell"] },
        { "tierras", ["telurometro", "1630-2fc", "1625-2", "1664fc", "fluke"] },
        { "scopemeter", ["osciloscopio", "190-204", "125b", "fluke"] },
        { "osciloscopio", ["scopemeter", "190-204", "125b", "fluke"] },
        { "osciloscopios", ["scopemeter", "190-204", "125b", "fluke"] },
        { "vibracion", ["vibraciones", "805", "810", "830", "fluke"] },
        { "vibraciones", ["vibracion", "805", "810", "830", "fluke"] },
        { "fluke", ["multimetro", "pinza", "tester", "termografia", "87v", "179", "376fc", "t6"] },

        // Sistemas de Alimentación Ininterrumpida (UPS), Racks y Protección (APC)
        { "ups", ["apc", "sai", "nobreak", "smart-ups", "back-ups", "easy", "srt", "srtl", "smt", "srv"] },
        { "upss", ["apc", "sai", "nobreak", "smart-ups", "back-ups", "easy", "srt", "srtl", "smt", "srv"] },
        { "sai", ["ups", "apc", "smart-ups", "back-ups", "nobreak", "srt", "smt"] },
        { "nobreak", ["ups", "apc", "smart-ups", "back-ups", "sai"] },
        { "bateria", ["rbc", "apcrbc", "apc", "bt521", "srt192bp", "litio", "lifepo4", "vrla", "syltech", "sylvania"] },
        { "baterias", ["rbc", "apcrbc", "apc", "bt521", "srt192bp", "litio", "lifepo4", "vrla", "syltech", "sylvania"] },
        { "pdu", ["rack", "apc", "ap8858", "ap8959", "ap7921", "epdu", "rPDU"] },
        { "pdus", ["rack", "apc", "ap8858", "ap8959", "ap7921", "epdu", "rPDU"] },
        { "rack", ["gabinete", "netshelter", "ar3100", "ar3300", "ar100", "ar3150", "apc", "belden", "patchpanel"] },
        { "racks", ["gabinete", "netshelter", "ar3100", "ar3300", "ar100", "ar3150", "apc", "belden", "patchpanel"] },
        { "ats", ["conmutador", "transferencia", "ap4421a", "ap4422a", "ap4423a", "ap4430a", "apc"] },
        { "regulador", ["voltaje", "line-r", "le600", "le1200", "apc"] },
        { "reguladores", ["voltaje", "line-r", "le600", "le1200", "apc"] },
        { "apc", ["ups", "smart-ups", "back-ups", "netshelter", "pdu", "srt", "smt", "srtl", "rbc"] },
        { "smart-ups", ["ups", "srt", "srtl", "smt", "smx", "smc", "apc"] },
        { "smartups", ["ups", "srt", "srtl", "smt", "smx", "smc", "apc"] },
        { "back-ups", ["ups", "bvx", "be500", "br1500", "bw650", "apc"] },
        { "backups", ["ups", "bvx", "be500", "br1500", "bw650", "apc"] },
        { "symmetra", ["ups", "modular", "sy16k48h", "sypm", "apc"] },

        // Iluminación LED Industrial, Comercial, Vial y Solar (Sylvania)
        { "iluminacion", ["sylvania", "led", "luminaria", "reflector", "campana", "panel", "tubo"] },
        { "luminaria", ["sylvania", "led", "panel", "campana", "reflector", "tubo", "downlight", "estanca"] },
        { "luminarias", ["sylvania", "led", "panel", "campana", "reflector", "tubo", "downlight", "estanca"] },
        { "lampara", ["sylvania", "led", "toledo", "t8", "t5", "e27", "e40"] },
        { "lamparas", ["sylvania", "led", "toledo", "t8", "t5", "e27", "e40"] },
        { "reflector", ["sylvania", "jeta", "sylveo", "flood", "proyector", "ip65", "ip66"] },
        { "reflectores", ["sylvania", "jeta", "sylveo", "flood", "proyector", "ip65", "ip66"] },
        { "proyector", ["reflector", "sylvania", "jeta", "sylveo", "sylflood"] },
        { "proyectores", ["reflector", "sylvania", "jeta", "sylveo", "sylflood"] },
        { "campana", ["sylvania", "highbay", "gc350", "gc109", "ufo", "canopy", "industrial"] },
        { "campanas", ["sylvania", "highbay", "gc350", "gc109", "ufo", "canopy", "industrial"] },
        { "highbay", ["campana", "sylvania", "gc350", "gc109", "ufo"] },
        { "high-bay", ["campana", "sylvania", "gc350", "gc109", "ufo"] },
        { "hermetica", ["estanca", "triproof", "sylvania", "ip65", "ip66", "chasis", "t8"] },
        { "hermeticas", ["estanca", "triproof", "sylvania", "ip65", "ip66", "chasis", "t8"] },
        { "triproof", ["hermetica", "estanca", "sylvania", "ip65", "ip66"] },
        { "panel", ["sylvania", "backlit", "slim", "60x60", "downlight", "plafon", "led"] },
        { "paneles", ["sylvania", "backlit", "slim", "60x60", "downlight", "plafon", "led"] },
        { "plafon", ["panel", "downlight", "sylvania", "backlit"] },
        { "downlight", ["ojo", "buey", "embutir", "sylvania", "redondo", "cuadrado"] },
        { "downlights", ["ojo", "buey", "embutir", "sylvania", "redondo", "cuadrado"] },
        { "tubo", ["sylvania", "t8", "t5", "vidrio", "policarbonato", "g13", "led"] },
        { "tubos", ["sylvania", "t8", "t5", "vidrio", "policarbonato", "g13", "led"] },
        { "alumbrado", ["publico", "vial", "syl-street", "sylvania", "farola", "nema"] },
        { "vial", ["alumbrado", "syl-street", "sylvania", "publico"] },
        { "farola", ["alumbrado", "syl-street", "sylvania", "publico"] },
        { "farolas", ["alumbrado", "syl-street", "sylvania", "publico"] },
        { "emergencia", ["sylvania", "r1", "salida", "exit", "bateria", "autonoma"] },
        { "antiexplosion", ["sylsecure", "bc5401", "ul844", "explosion", "proof", "sylvania"] },
        { "solar", ["fotovoltaico", "syl-street", "syltech", "inversor", "panel", "sylvania"] },
        { "fotovoltaico", ["solar", "inversor", "mppt", "syltech", "sylvania"] },
        { "sylvania", ["luminaria", "reflector", "campana", "panel", "tubo", "led", "syl-street", "jeta", "sylveo", "sylsecure", "toledo"] },

        // Conectividad Industrial, Distribución Aérea y Media Tensión (Hubbell)
        { "hubbell", ["hbl", "twist-lock", "kellems", "circuit-lock", "spikeshield", "chance", "anderson", "fargo", "gfr", "m3d", "altd"] },
        { "twist-lock", ["hubbell", "hbl2311", "hbl2321", "hbl2620", "hbl2710", "hbl2720", "vuelta", "cs6365c"] },
        { "twistlock", ["twist-lock", "hubbell", "hbl2311", "hbl2620", "hbl2710", "hbl2720"] },
        { "kellems", ["hubbell", "malla", "sujetacables", "prensaestopa", "07401043", "073031200", "02201037"] },
        { "clavija", ["enchufe", "conector", "hbl5266c", "hbl2311", "hbl2621", "hbl430p7w", "hubbell"] },
        { "clavijas", ["enchufe", "conector", "hbl5266c", "hbl2311", "hbl2621", "hbl430p7w", "hubbell"] },
        { "tomacorriente", ["receptaculo", "toma", "hbl5262", "hbl5362", "gfr15", "gfr20", "hbl8200gy", "hubbell"] },
        { "tomacorrientes", ["receptaculo", "toma", "hbl5262", "hbl5362", "gfr15", "gfr20", "hbl8200gy", "hubbell"] },
        { "enchufe", ["clavija", "tomacorriente", "conector", "hbl5266c", "hubbell"] },
        { "enchufes", ["clavija", "tomacorriente", "conector", "hbl5266c", "hubbell"] },
        { "gfci", ["autoguard", "gfr15", "gfr20", "gfsg8200gry", "gfsg8300w", "falla", "hubbell"] },
        { "afci", ["arco", "afr15trbk", "afr20trbk", "hubbell"] },
        { "hospitalario", ["hospital", "hbl8200gy", "hbl8300gy", "hbl8300sga", "snap8210w", "gfsg8300w", "hubbell"] },
        { "hospital", ["hospitalario", "hbl8200gy", "hbl8300gy", "hbl4mgrpt6", "hubbell"] },
        { "pin", ["sleeve", "iec60309", "hbl320r4w", "hbl430p7w", "hbl460r7w", "hbls4100r5w", "hubbell"] },
        { "sleeve", ["pin", "iec60309", "hbl320r4w", "hbl430p7w", "hbl460r7w", "hbls4100r5w", "hubbell"] },
        { "iec60309", ["pin", "sleeve", "hbl320r4w", "hbl430p7w", "hbl460r7w", "hubbell"] },
        { "circuit-lock", ["desconectador", "hblds30", "hblds60", "hblds100", "hblds30vfd", "nema4x", "hubbell"] },
        { "desconectador", ["circuit-lock", "hblds30", "hblds60", "hblds100", "seccionador", "hubbell"] },
        { "desconectadores", ["circuit-lock", "hblds30", "hblds60", "hblds100", "seccionador", "hubbell"] },
        { "seccionador", ["cuchilla", "m3d66a", "m3c156b", "altd06200r", "bp3r1m", "bprd061", "chance", "hubbell"] },
        { "seccionadores", ["cuchilla", "m3d66a", "m3c156b", "altd06200r", "bp3r1m", "bprd061", "chance", "hubbell"] },
        { "pertiga", ["seccionador", "cuchilla", "m3d66a", "s1520aa", "chance", "fargo", "hubbell"] },
        { "cuchilla", ["seccionador", "m3d66a", "m3c156b", "altd06200r", "chance", "hubbell"] },
        { "cuchillas", ["seccionador", "m3d66a", "m3c156b", "altd06200r", "chance", "hubbell"] },
        { "cam-type", ["unipolar", "hbl15mbk", "hbl300mbk", "hbl400mbk", "hubbell"] },
        { "camlock", ["cam-type", "unipolar", "hbl400mbk", "hbl300mbk", "hubbell"] },
        { "malla", ["kellems", "sujetacables", "02201037", "02401037", "07401043", "hubbell"] },
        { "mallas", ["kellems", "sujetacables", "02201037", "02401037", "07401043", "hubbell"] },
        { "prensaestopa", ["kellems", "cord", "07401043", "073031200", "hubbell"] },
        { "prensaestopas", ["kellems", "cord", "07401043", "073031200", "hubbell"] },
        { "grapa", ["conector", "s1520aa", "ga106l", "bc20", "gc4g4", "gc5g5", "anderson", "fargo", "hubbell"] },
        { "grapas", ["conector", "s1520aa", "ga106l", "bc20", "gc4g4", "gc5g5", "anderson", "fargo", "hubbell"] },
        { "empalme", ["splice", "glsf402a", "gl401", "gl110", "vaus66", "fwls2102", "fargo", "hubbell"] },
        { "empalmes", ["splice", "glsf402a", "gl401", "gl110", "vaus66", "fwls2102", "fargo", "hubbell"] },
        { "retencion", ["deadend", "gd4442a", "sw7195lb", "asod3981n", "fwde1102", "dgfw4554", "fargo", "hubbell"] },
        { "preformado", ["fwde1102", "fwls2102", "bde9102", "dgfw4554", "fargo", "hubbell"] },
        { "preformados", ["fwde1102", "fwls2102", "bde9102", "dgfw4554", "fargo", "hubbell"] },
        { "versa-crimp", ["ponchadora", "vacl214", "vcel02114s1", "vcbp63", "vc63sp", "anderson", "hubbell"] },
        { "spikeshield", ["supresor", "hbl8p132s", "hbl4p132s", "hbl3p132s", "hubbell"] },
        { "chance", ["seccionador", "m3d66a", "m3c156b", "altd06200r", "bp3r1m", "bprd061", "hubbell"] },
        { "anderson", ["conector", "terminal", "vacl214", "ga9404", "gc4g4", "versa-seal", "hubbell"] },
        { "fargo", ["retencion", "empalme", "grapa", "gd4442a", "glsf402a", "s1520aa", "fwde1102", "hubbell"] },

        // Abrasivos Industriales, Acabado y Herramientas de Lijado (3M)
        { "3m", ["cubitron", "scotch-brite", "xtract", "roloc", "hookit", "trizact", "bristle", "abrasivo", "1182c", "1187c", "982c", "984f", "775l", "710w"] },
        { "cubitron", ["3m", "1182c", "1187c", "982c", "987c", "984f", "969f", "967a", "775l", "710w", "1184f", "desbaste", "disco"] },
        { "scotch-brite", ["3m", "abrasivo", "bristle", "unitized", "7447", "clean", "strip", "acabado", "cepillo"] },
        { "scotchbrite", ["scotch-brite", "3m", "bristle", "7447", "acabado", "cepillo"] },
        { "xtract", ["3m", "cubitron", "775l", "710w", "360l", "236u", "900dz", "aspiracion", "lijadora"] },
        { "roloc", ["3m", "cambio", "rapido", "cubitron", "982c", "984f", "782c", "787c", "disco", "plato"] },
        { "hookit", ["3m", "disco", "775l", "947a", "950u", "466la", "7447", "boina", "plato"] },
        { "trizact", ["3m", "banda", "disco", "237aa", "307ea", "337dc", "466la", "acabado"] },
        { "bristle", ["3m", "scotch-brite", "cepillo", "radial", "disco", "decapado"] },
        { "abrasivo", ["3m", "cubitron", "scotch-brite", "lija", "disco", "banda", "desbaste", "rueda"] },
        { "abrasivos", ["3m", "cubitron", "scotch-brite", "lija", "disco", "banda", "desbaste", "rueda"] },
        { "lija", ["3m", "abrasivo", "disco", "banda", "pliego", "hookit", "xtract", "236u", "775l", "7447"] },
        { "lijas", ["3m", "abrasivo", "disco", "banda", "pliego", "hookit", "xtract", "236u", "775l", "7447"] },
        { "lijadora", ["3m", "xtract", "rotoorbital", "neumatica", "elite", "aspiracion"] },
        { "lijadoras", ["3m", "xtract", "rotoorbital", "neumatica", "elite", "aspiracion"] },
        { "disco", ["3m", "cubitron", "scotch-brite", "roloc", "fibra", "laminas", "corte", "desbaste", "710w", "775l", "1182c"] },
        { "discos", ["3m", "cubitron", "scotch-brite", "roloc", "fibra", "laminas", "corte", "desbaste", "710w", "775l", "1182c"] },
        { "desbaste", ["3m", "cubitron", "1182c", "1187c", "982c", "782c", "fibra", "disco", "amoladora"] },
        { "corte", ["3m", "cubitron", "silver", "t41", "rueda", "disco", "inoxidable"] },
        { "amoladora", ["3m", "angular", "electrica", "neumatica", "desbaste", "corte", "plato"] },
        { "amoladoras", ["3m", "angular", "electrica", "neumatica", "desbaste", "corte", "plato"] },
        { "esmeril", ["amoladora", "desbaste", "corte", "3m", "cubitron", "disco"] },
        { "esmeriladora", ["amoladora", "desbaste", "corte", "3m", "cubitron", "disco"] },
        { "pulidora", ["lijadora", "boina", "bristle", "scotch-brite", "3m", "acabado"] },
        { "banda", ["3m", "cubitron", "trizact", "1184f", "984f", "237aa", "scotch-brite", "abrasiva"] },
        { "bandas", ["3m", "cubitron", "trizact", "1184f", "984f", "237aa", "scotch-brite", "abrasiva"] },
        { "cepillo", ["3m", "scotch-brite", "bristle", "radial", "laminas", "decapado"] },
        { "cepillos", ["3m", "scotch-brite", "bristle", "radial", "laminas", "decapado"] },
        { "rueda", ["3m", "scotch-brite", "unitized", "convoluted", "decapado", "desbaste", "corte"] },
        { "ruedas", ["3m", "scotch-brite", "unitized", "convoluted", "decapado", "desbaste", "corte"] },
        { "plato", ["soporte", "respaldo", "roloc", "hookit", "m14", "3m", "xtract"] },
        { "aspiradora", ["aspiracion", "xtract", "3m", "64159", "polvo", "filtro", "hepa"] },
        { "aspiracion", ["aspiradora", "xtract", "3m", "64159", "polvo", "filtro", "hepa"] },
        { "decapado", ["clean", "strip", "scotch-brite", "bristle", "3m", "oxido"] },
        { "laminas", ["3m", "cubitron", "969f", "967a", "769f", "cepillo", "disco"] },
        { "flap", ["laminas", "969f", "967a", "769f", "3m", "cubitron"] },
        { "flaps", ["laminas", "969f", "967a", "769f", "3m", "cubitron"] },

        // Automatización, Control, Seguridad y Sensores (Allen-Bradley / Rockwell Automation)
        { "allen", ["allen-bradley", "rockwell", "powerflex", "micro800", "panelview", "guardmaster", "140g", "140m", "100-c", "800f"] },
        { "bradley", ["allen-bradley", "rockwell", "powerflex", "micro800", "panelview", "guardmaster", "140g", "140m", "100-c", "800f"] },
        { "allen-bradley", ["rockwell", "powerflex", "micro800", "panelview", "guardmaster", "140g", "140m", "100-c", "1492", "800f"] },
        { "rockwell", ["allen-bradley", "powerflex", "micro800", "panelview", "guardmaster", "stratix", "2080", "2711r"] },
        { "powerflex", ["allen-bradley", "variador", "22f", "25a", "25b", "4m", "523", "525"] },
        { "micro800", ["allen-bradley", "plc", "micro810", "micro820", "micro830", "micro850", "2080", "2085"] },
        { "micro810", ["allen-bradley", "plc", "micro800", "2080-lc10"] },
        { "micro820", ["allen-bradley", "plc", "micro800", "2080-lc20"] },
        { "micro830", ["allen-bradley", "plc", "micro800", "2080-lc30"] },
        { "micro850", ["allen-bradley", "plc", "micro800", "2080-lc50", "2085"] },
        { "micrologix", ["allen-bradley", "plc", "micro800", "2080", "1761"] },
        { "compactlogix", ["allen-bradley", "plc", "micro850", "1734", "2080"] },
        { "panelview", ["allen-bradley", "hmi", "terminal", "grafico", "2711r"] },
        { "stratix", ["allen-bradley", "ethernet", "switch", "1783", "1585"] },
        { "guardmaster", ["allen-bradley", "seguridad", "440r", "440c", "440g", "440k", "440n", "440e"] },
        { "guardshield", ["allen-bradley", "cortina", "optica", "seguridad", "440l", "445l", "450l"] },
        { "smc", ["allen-bradley", "arrancador", "suave", "150", "150-c", "150-f"] },
        { "minotaur", ["allen-bradley", "seguridad", "rele", "guardmaster", "440r"] },
        { "visisight", ["allen-bradley", "sensor", "fotoelectrico", "42js", "42jt"] },
        { "rightsight", ["allen-bradley", "sensor", "fotoelectrico", "42ef"] },
        { "worldprox", ["allen-bradley", "sensor", "proximidad", "inductivo", "872c"] },
        { "sensaguard", ["allen-bradley", "enclavamiento", "seguridad", "rfid", "440n"] },
        { "io-link", ["allen-bradley", "1734-4iol", "1732e", "sensor", "inteligente", "lumberg", "belden"] },
        { "fotoelectrico", ["allen-bradley", "sensor", "42kd", "42js", "42jt", "42ef", "42g", "42cm", "45"] },
        { "fotoelectricos", ["allen-bradley", "sensor", "42kd", "42js", "42jt", "42ef", "42g", "42cm", "45"] },
        { "inductivo", ["allen-bradley", "sensor", "proximidad", "871c", "871tm", "871fm", "872c"] },
        { "inductivos", ["allen-bradley", "sensor", "proximidad", "871c", "871tm", "871fm", "872c"] },
        { "capacitivo", ["allen-bradley", "sensor", "proximidad", "875c", "875cp"] },
        { "ultrasonico", ["allen-bradley", "sensor", "873m", "873p"] },
        { "ultrasonicos", ["allen-bradley", "sensor", "873m", "873p"] },
        { "proximidad", ["allen-bradley", "sensor", "inductivo", "capacitivo", "871c", "872c", "875c"] },
        { "encoder", ["allen-bradley", "842e", "844d", "845h", "incremental", "absoluto"] },
        { "encoders", ["allen-bradley", "842e", "844d", "845h", "incremental", "absoluto"] },
        { "cortina", ["guardshield", "440l", "445l", "450l", "seguridad", "optica", "allen-bradley"] },
        { "enclavamiento", ["guardmaster", "440g", "440k", "440n", "440f", "442g", "seguridad", "allen-bradley"] },
        { "rfid", ["allen-bradley", "56rf", "sensaguard", "440n", "etiqueta", "transceptor"] },
        { "presostato", ["presion", "836p", "836t", "allen-bradley"] },
        { "carrera", ["limite", "802t", "802m", "802b", "440p", "interruptor", "allen-bradley"] },
        { "baliza", ["torreta", "855t", "855h", "855p", "854j", "senalizacion", "allen-bradley"] },
        { "torreta", ["baliza", "855t", "855h", "855p", "854j", "luminosa", "allen-bradley"] },
        { "sirena", ["alarma", "855h", "855hm", "855p", "bocina", "allen-bradley"] },
        { "pulsador", ["boton", "800f", "800fp", "800fm", "800t", "800h", "440e", "allen-bradley"] },
        { "pulsadores", ["boton", "800f", "800fp", "800fm", "800t", "800h", "440e", "allen-bradley"] },
        { "piloto", ["indicador", "luminoso", "800f", "800fp", "800t", "led", "allen-bradley"] },
        { "temporizador", ["rele", "700-fs", "700-fe", "700-ht", "timer", "allen-bradley"] },
        { "hmi", ["panelview", "2711r", "terminal", "grafico", "pantalla", "allen-bradley"] },
        { "bornera", ["bloque", "terminal", "1492", "1492-j", "1492-l", "allen-bradley", "weidmuller"] },
        { "sensor", ["fotoelectrico", "proximidad", "ultrasonico", "42jt", "42ef", "871c", "872c", "873p", "allen-bradley"] },
        { "sensores", ["fotoelectrico", "proximidad", "ultrasonico", "42jt", "42ef", "871c", "872c", "873p", "allen-bradley"] },
        { "seguridad", ["guardmaster", "guardshield", "440r", "440c", "440g", "440k", "440l", "440e", "allen-bradley"] },

        // Cables Industriales, Redes Ethernet y Conectividad (Belden / Hirschmann / Lumberg)
        { "belden", ["hirschmann", "lumberg", "datatuff", "beldfoil", "cable", "ethernet", "switch", "vfd", "29500", "8760", "9841", "brs20"] },
        { "hirschmann", ["belden", "switch", "ethernet", "industrial", "brs20", "brs30", "brs40", "bat867", "hios", "riel"] },
        { "lumberg", ["belden", "io-link", "cordset", "m12", "m8", "conector", "0911", "0930"] },
        { "datatuff", ["belden", "ethernet", "cat5e", "cat6", "cat6a", "7923a", "7924a", "cable"] },
        { "beldfoil", ["belden", "apantallado", "8760", "8761", "9841", "3105a", "cable"] },
        { "profibus", ["belden", "3079a", "cable", "bus", "campo", "rs485"] },
        { "devicenet", ["belden", "3082a", "3084a", "cable", "0905"] },
        { "rs485", ["rs-485", "belden", "9841", "9842", "3105a", "3106a", "3107a", "profibus", "modbus"] },
        { "rs-485", ["rs485", "belden", "9841", "9842", "3105a", "3106a", "3107a", "profibus", "modbus"] },
        { "coaxial", ["coax", "triax", "belden", "rg59", "rg6", "rg11", "1694a", "1505a", "bnc"] },
        { "coax", ["coaxial", "triax", "belden", "rg59", "rg6", "1694a", "1505a"] },
        { "triax", ["coaxial", "coax", "belden", "broadcast", "video"] },
        { "fibra", ["optica", "belden", "monomodo", "multimodo", "om3", "om4", "os2", "patchcord"] },
        { "optica", ["fibra", "belden", "monomodo", "multimodo", "om3", "om4", "os2"] },
        { "utp", ["cat5e", "cat6", "cat6a", "ethernet", "belden", "datatuff", "par", "trenzado"] },
        { "ftp", ["cat5e", "cat6", "cat6a", "apantallado", "ethernet", "belden", "datatuff"] },
        { "stp", ["cat5e", "cat6", "cat6a", "apantallado", "ethernet", "belden", "datatuff"] },
        { "cat5e", ["ethernet", "utp", "ftp", "datatuff", "belden", "1583a", "7923a"] },
        { "cat6", ["ethernet", "utp", "ftp", "datatuff", "belden", "2412", "2413", "7940a"] },
        { "cat6a", ["ethernet", "utp", "ftp", "datatuff", "belden", "10gx", "cat6"] },
        { "cat7", ["ethernet", "stp", "blindado", "belden", "10gb"] },
        { "ethernet", ["belden", "hirschmann", "switch", "datatuff", "cat6", "cat6a", "cat5e", "1585", "stratix"] },
        { "switch", ["switches", "hirschmann", "belden", "brs20", "brs30", "spider", "stratix", "ethernet"] },
        { "switches", ["switch", "hirschmann", "belden", "brs20", "brs30", "spider", "stratix", "ethernet"] },
        { "patch", ["patchcord", "patchpanel", "latiguillo", "belden", "cat6", "cat6a", "fibra"] },
        { "patchcord", ["patch", "latiguillo", "belden", "cat6", "cat6a", "fibra"] },
        { "patchpanel", ["patch", "panel", "parcheo", "belden", "rack", "keystone"] },
        { "termocupla", ["thermocouple", "kx", "tx", "jx", "ex", "belden", "1012a", "1018a", "instrumentacion"] },
        { "instrumentacion", ["belden", "pltc", "itc", "termocupla", "apantallado", "1030a", "8760", "8770"] },
        { "apantallado", ["blindado", "beldfoil", "belden", "malla", "instrumentacion", "8760", "9841"] },
        { "blindado", ["apantallado", "beldfoil", "belden", "armado", "malla", "vfd"] },
        { "cordset", ["m12", "m8", "lumberg", "belden", "conectorizado", "889d"] },
        { "m12", ["cordset", "conector", "lumberg", "belden", "889d", "ip67"] },
        { "m8", ["cordset", "conector", "lumberg", "belden", "ip67"] },
        { "valvula", ["din", "conector", "lumberg", "belden", "gdm", "gds"] },
        { "rj45", ["ethernet", "conector", "keystone", "jack", "cat6", "cat6a", "belden", "hirschmann"] },
        { "keystone", ["jack", "rj45", "modulo", "patchpanel", "belden"] },
        { "jack", ["keystone", "rj45", "conector", "belden"] },
        { "cable", ["cables", "belden", "vfd", "pltc", "rs485", "ethernet", "fibra", "coaxial", "29500", "8760"] },
        { "cables", ["cable", "belden", "vfd", "pltc", "rs485", "ethernet", "fibra", "coaxial"] },
        { "pltc", ["tray", "instrumentacion", "termocupla", "belden", "300v", "1030a", "1012a"] },
        { "tc", ["tray", "tc-er", "belden", "vfd", "600v", "29500"] },
        { "firewall", ["eagle", "hirschmann", "belden", "seguridad", "red", "industrial"] },
        { "wireless", ["wifi", "bat867", "hirschmann", "belden", "punto", "acceso", "industrial"] },
        { "router", ["hirschmann", "belden", "owl", "lte", "celular", "red", "industrial"] },
        { "wifi", ["wireless", "bat867", "hirschmann", "belden", "punto", "acceso"] },

        // Identificación Industrial, Etiquetado, Señalización, LOTO y Control de Derrames (Brady)
        { "brady", ["etiqueta", "impresora", "loto", "candado", "permasleeve", "spc", "senalamiento", "m511", "s3700", "bbp85", "bmp21", "bmp71"] },
        { "loto", ["brady", "bloqueo", "candado", "candados", "lockout", "tagout", "etiquetado", "seguridad", "valvula", "breaker"] },
        { "bloqueo", ["loto", "brady", "candado", "candados", "lockout", "tagout", "etiquetado", "consignacion"] },
        { "etiquetado", ["brady", "etiqueta", "etiquetas", "impresora", "rotuladora", "loto", "marcaje", "m511", "bmp21"] },
        { "candado", ["candados", "brady", "loto", "bloqueo", "lockout", "aluminio", "acero", "nylon", "llaves"] },
        { "candados", ["candado", "brady", "loto", "bloqueo", "lockout", "aluminio", "acero", "nylon"] },
        { "lockout", ["loto", "tagout", "brady", "bloqueo", "candado", "seguridad", "etiquetado"] },
        { "tagout", ["loto", "lockout", "brady", "tarjeta", "etiquetado", "bloqueo", "candado"] },
        { "etiqueta", ["etiquetas", "brady", "vinilo", "poliester", "poliimida", "autolaminable", "b-595", "b-427", "tht", "m21"] },
        { "etiquetas", ["etiqueta", "brady", "vinilo", "poliester", "poliimida", "autolaminable", "b-595", "b-427", "tht", "m21"] },
        { "impresora", ["impresoras", "rotuladora", "brady", "m511", "s3700", "bbp85", "bbp33", "bmp21", "bmp41", "bmp51", "bmp61", "bmp71", "i5100", "i7100"] },
        { "impresoras", ["impresora", "rotuladora", "brady", "m511", "s3700", "bbp85", "bbp33", "bmp21", "bmp71", "i5100", "i7100"] },
        { "rotuladora", ["rotuladoras", "impresora", "brady", "m511", "bmp21", "bmp41", "bmp51", "bmp61", "bmp71"] },
        { "rotuladoras", ["rotuladora", "impresora", "brady", "m511", "bmp21", "bmp41", "bmp51", "bmp61", "bmp71"] },
        { "marcador", ["marcadores", "brady", "cable", "tuberia", "autolaminable", "permasleeve", "b-427", "b-946"] },
        { "marcadores", ["marcador", "brady", "cables", "tuberia", "autolaminable", "permasleeve", "b-427", "b-946"] },
        { "termocontraible", ["permasleeve", "poliolefina", "manga", "brady", "b-342", "pspt", "bm71", "cable"] },
        { "permasleeve", ["termocontraible", "poliolefina", "manga", "brady", "b-342", "pspt", "bm71", "cable"] },
        { "ribbon", ["ribbons", "cinta", "impresion", "brady", "r4300", "r4900", "r6000", "r6100", "b30-r"] },
        { "ribbons", ["ribbon", "cinta", "impresion", "brady", "r4300", "r4900", "r6000", "b30-r"] },
        { "cinta", ["cintas", "ribbon", "brady", "vinilo", "b-595", "b-946", "barricada", "tuberia"] },
        { "cintas", ["cinta", "ribbons", "brady", "vinilo", "b-595", "b-946", "tuberia"] },
        { "senal", ["senales", "senalizacion", "senalamiento", "brady", "seguridad", "riesgo", "peligro", "osha", "ansi"] },
        { "senales", ["senal", "senalizacion", "senalamiento", "brady", "seguridad", "riesgo", "peligro", "osha"] },
        { "senalizacion", ["senal", "senales", "senalamiento", "brady", "seguridad", "tuberia", "arco", "ghs"] },
        { "tuberia", ["tuberias", "marcador", "marcadores", "flujo", "flecha", "b-946", "brady", "asme"] },
        { "absorbente", ["absorbentes", "spc", "brady", "derrame", "aceite", "universal", "toalla", "rollo", "calceta"] },
        { "absorbentes", ["absorbente", "spc", "brady", "derrames", "aceite", "universal", "toallas", "rollos"] },
        { "derrame", ["derrames", "absorbente", "absorbentes", "spc", "brady", "kit", "tarima", "contencion"] },
        { "derrames", ["derrame", "absorbentes", "spc", "brady", "kit", "tarima", "antiderrame", "contencion"] },
        { "spc", ["brady", "absorbente", "absorbentes", "derrame", "derrames", "ska", "sko", "skh", "env", "tarima"] },
        { "tarima", ["antiderrame", "contencion", "derrames", "spc", "brady", "pallet"] },
        { "antiderrame", ["tarima", "contencion", "derrames", "spc", "brady", "kit"] },
        { "m511", ["brady", "impresora", "portatil", "m4", "m5", "bluetooth", "etiqueta"] },
        { "s3700", ["brady", "impresora", "multicolor", "b30", "b30c", "s3100", "senales"] },
        { "bbp85", ["brady", "impresora", "gran formato", "senalamientos", "b-595", "13511"] },
        { "bbp33", ["brady", "bbp31", "i3300", "b33", "b30", "impresora", "escritorio"] },
        { "bmp21", ["bmp21-plus", "m21", "brady", "impresora", "portatil", "b-427", "b-595"] },
        { "bmp41", ["brady", "impresora", "portatil", "mc", "mc1", "m61", "etiqueta"] },
        { "bmp51", ["bmp53", "brady", "impresora", "portatil", "mc", "mc1", "m61"] },
        { "bmp61", ["m61", "tls2200", "ptl", "brady", "impresora", "portatil"] },
        { "bmp71", ["m71", "bm71", "brady", "impresora", "portatil", "permasleeve"] },
        { "i3300", ["bbp33", "b33", "b30", "brady", "impresora", "escritorio"] },
        { "i5100", ["i7100", "tht", "brady", "impresora", "industrial", "ribbon"] },
        { "i7100", ["i5100", "tht", "r43", "r60", "brady", "impresora", "industrial"] },
        { "autolaminable", ["b-427", "vinilo", "cable", "etiqueta", "m21", "m4", "tht", "brady"] },
        { "vinilo", ["b-595", "b-427", "b-946", "cinta", "etiqueta", "brady"] },
        { "poliester", ["b-423", "b-428", "b-483", "b-488", "b-599", "b-302", "etiqueta", "brady"] },
        { "poliamida", ["poliimida", "kapton", "esd", "b-717", "b-718", "b-719", "pcb", "brady"] },
        { "bradyglo", ["fotoluminiscente", "luminoso", "emergencia", "b-526", "b-324", "brady"] },
        { "arco", ["electrico", "arc flash", "nfpa", "etiqueta", "senalamiento", "brady"] },

        // Variadores, Instrumentación, Climatización, Refrigeración e Hidráulica (Danfoss)
        { "danfoss", ["vlt", "vacon", "fc302", "fc51", "fc102", "fc202", "fc280", "mcd", "mbs", "aks", "kp", "evr", "pvg", "plus1"] },
        { "vlt", ["danfoss", "variador", "fc51", "fc102", "fc202", "fc280", "fc302", "mcd", "microdrive", "automationdrive", "aquadrive", "hvacdrive"] },
        { "vacon", ["danfoss", "variador", "nxp", "nxs", "100", "20", "frecuencia", "drive"] },
        { "automationdrive", ["vlt", "fc302", "fc301", "danfoss", "variador", "frecuencia"] },
        { "microdrive", ["vlt", "fc51", "ic2-micro", "danfoss", "variador", "compacto"] },
        { "aquadrive", ["vlt", "fc202", "danfoss", "variador", "agua", "bombeo"] },
        { "hvacdrive", ["vlt", "fc102", "danfoss", "variador", "hvac", "climatizacion"] },
        { "fc51", ["vlt", "microdrive", "danfoss", "variador", "frecuencia"] },
        { "fc102", ["vlt", "hvacdrive", "danfoss", "variador", "frecuencia", "hvac"] },
        { "fc202", ["vlt", "aquadrive", "danfoss", "variador", "frecuencia", "agua"] },
        { "fc280", ["vlt", "mididrive", "danfoss", "variador", "frecuencia"] },
        { "fc302", ["vlt", "automationdrive", "danfoss", "variador", "frecuencia"] },
        { "mcd", ["danfoss", "arrancador", "suave", "mcd600", "mcd500", "mcd201", "vlt"] },
        { "suave", ["arrancador", "mcd", "danfoss", "soft", "starter", "motor"] },
        { "presostatos", ["presostato", "kp", "kpi", "rt", "danfoss", "interruptor", "presion"] },
        { "termostato", ["termostatos", "kp", "rt", "erc", "ecl", "danfoss", "temperatura"] },
        { "termostatos", ["termostato", "kp", "rt", "erc", "ecl", "danfoss", "temperatura"] },
        { "transmisor", ["transmisores", "mbs", "aks", "dst", "mbt", "danfoss", "sensor", "presion", "temperatura"] },
        { "transmisores", ["transmisor", "mbs", "aks", "dst", "mbt", "danfoss", "sensores", "presion", "temperatura"] },
        { "mbs", ["transmisor", "presion", "danfoss", "mbs3000", "mbs3200", "mbs1700", "sensor"] },
        { "aks", ["transmisor", "sensor", "presion", "danfoss", "aks32", "aks32r", "aks3000", "aks2050"] },
        { "dst", ["transmisor", "presion", "danfoss", "p070", "p110", "p140", "sensor"] },
        { "kpi", ["kp", "presostato", "danfoss", "interruptor", "presion"] },
        { "kp", ["kpi", "rt", "presostato", "termostato", "danfoss", "kp1", "kp15", "kp35"] },
        { "ev220b", ["ev210b", "ev250b", "evr", "valvula", "solenoide", "danfoss", "bobina"] },
        { "ev210b", ["ev220b", "ev250b", "valvula", "solenoide", "danfoss"] },
        { "ev250b", ["ev220b", "ev210b", "valvula", "solenoide", "danfoss"] },
        { "evr", ["ev220b", "evu", "valvula", "solenoide", "refrigeracion", "danfoss"] },
        { "solenoide", ["solenoides", "valvula", "evr", "ev220b", "ev210b", "ev250b", "bobina", "danfoss"] },
        { "solenoides", ["solenoide", "valvulas", "evr", "ev220b", "ev210b", "bobina", "danfoss"] },
        { "refrigeracion", ["cooling", "hvac", "danfoss", "compresor", "evr", "t2", "te2", "optyma", "ak-cc", "erc"] },
        { "climatizacion", ["hvac", "heating", "cooling", "danfoss", "ab-qm", "ecl", "ame", "variador"] },
        { "hvac", ["climatizacion", "refrigeracion", "fc102", "ab-qm", "ecl", "ame", "danfoss"] },
        { "compresor", ["compresores", "scroll", "maneurop", "performer", "mtz", "sh", "dsh", "danfoss"] },
        { "compresores", ["compresor", "scroll", "maneurop", "performer", "mtz", "sh", "dsh", "danfoss"] },
        { "maneurop", ["compresor", "mt", "mtz", "ntz", "danfoss", "refrigeracion"] },
        { "performer", ["compresor", "scroll", "sm", "sy", "sh", "danfoss", "refrigeracion"] },
        { "optyma", ["unidad", "condensadora", "refrigeracion", "danfoss", "slim", "pack"] },
        { "secador", ["filtro", "dml", "dcl", "dmb", "dcb", "refrigeracion", "danfoss"] },
        { "expansion", ["valvula", "termostatica", "t2", "te2", "tge", "akv", "ets", "danfoss"] },
        { "termostatica", ["expansion", "valvula", "radiador", "mtrv", "t2", "te2", "danfoss"] },
        { "calefaccion", ["heating", "valvula", "actuador", "ab-qm", "ecl", "intercambiador", "danfoss"] },
        { "actuador", ["actuadores", "ame", "amv", "abv", "twa", "valvula", "danfoss"] },
        { "actuadores", ["actuador", "ame", "amv", "abv", "twa", "valvulas", "danfoss"] },
        { "intercambiador", ["placas", "micro plate", "bphe", "calor", "xb", "danfoss"] },
        { "hidraulica", ["hidraulico", "pvg", "orbital", "omm", "omp", "omr", "ospf", "ospd", "plus1", "danfoss"] },
        { "hidraulico", ["hidraulica", "motor", "bomba", "pvg", "orbital", "ospf", "danfoss"] },
        { "bomba", ["bombas", "app", "pah", "isave", "pistones", "pvh", "pve", "d1p", "danfoss"] },
        { "bombas", ["bomba", "app", "pah", "isave", "pistones", "pvh", "d1p", "danfoss"] },
        { "pvg", ["valvula", "proporcional", "direccional", "hidraulica", "danfoss", "pvg32", "pvg100"] },
        { "orbital", ["motor", "hidraulico", "omm", "omp", "omr", "oms", "omt", "xlh", "danfoss"] },
        { "plus1", ["plus+1", "controlador", "pantalla", "hmi", "mc", "dp", "danfoss"] },
        { "motorreductor", ["motorreductores", "vlt", "fcm", "fcd", "onegear", "danfoss"] },
        { "motorreductores", ["motorreductor", "vlt", "fcm", "fcd", "onegear", "danfoss"] },

        // Herramientas Eléctricas, Láser, Almacenaje TSTAK, Accesorios y Fijaciones (DeWalt)
        { "dewalt", ["taladro", "rotomartillo", "amoladora", "sierra", "impacto", "flexvolt", "xr", "tstak", "dcd", "dcf", "dcg", "dch", "dcs", "dwst"] },
        { "taladro", ["taladros", "percutor", "atornillador", "magnetico", "dcd", "dwd", "xr", "brushless", "dewalt"] },
        { "taladros", ["taladro", "percutor", "atornillador", "dcd", "dwd", "xr", "dewalt"] },
        { "rotomartillo", ["rotomartillos", "martillo", "sds", "demoledor", "dch", "d25", "dewalt"] },
        { "rotomartillos", ["rotomartillo", "martillo", "sds", "demoledor", "dch", "d25", "dewalt"] },
        { "atornillador", ["atornilladores", "impacto", "taladro", "dcf", "dw2", "xr", "dewalt"] },
        { "atornilladores", ["atornillador", "impacto", "taladro", "dcf", "xr", "dewalt"] },
        { "impacto", ["llave", "atornillador", "dcf894", "dcf899", "dcf", "torque", "dewalt"] },
        { "sierra", ["sierras", "circular", "ingletadora", "caladora", "sable", "mesa", "dcs", "dwe", "dewalt"] },
        { "sierras", ["sierra", "circular", "ingletadora", "caladora", "sable", "dcs", "dwe", "dewalt"] },
        { "caladora", ["sierra", "caladoras", "dcs334", "dwe349", "pendular", "dewalt"] },
        { "circular", ["sierra", "dcs570", "dcs573", "dwe575", "flexvolt", "dewalt"] },
        { "ingletadora", ["sierra", "dws780", "dcs781", "telescopica", "dewalt"] },
        { "sable", ["sierra", "dcs367", "dcs389", "dwe305", "demoledora", "dewalt"] },
        { "demoledor", ["martillo", "rotomartillo", "sds max", "hex", "d25", "dch", "dewalt"] },
        { "martillo", ["martillos", "rotomartillo", "demoledor", "sds", "dch", "d25", "dewalt"] },
        { "martillos", ["martillo", "rotomartillo", "demoledor", "sds", "dch", "d25", "dewalt"] },
        { "sds", ["sds plus", "sds max", "rotomartillo", "broca", "cincel", "dch", "d25", "dt", "dewalt"] },
        { "flexvolt", ["54v", "xr", "bateria", "cargador", "dcb547", "dcs", "dcg", "dch", "dewalt"] },
        { "xr", ["18v", "12v", "brushless", "flexvolt", "bateria", "dcd", "dcf", "dch", "dewalt"] },
        { "brushless", ["sin escobillas", "xr", "dcd", "dcf", "dcg", "dch", "dcs", "dewalt"] },
        { "cargador", ["cargadores", "bateria", "dcb", "xr", "flexvolt", "dewalt"] },
        { "cargadores", ["cargador", "bateria", "dcb", "xr", "flexvolt", "dewalt"] },
        { "laser", ["nivel", "distanciometro", "verde", "rojo", "360", "dce089", "dw088", "dw089", "dewalt"] },
        { "nivel", ["niveles", "laser", "optico", "autonivelante", "dw088", "dw089", "dw096", "dce089", "dewalt"] },
        { "niveles", ["nivel", "laser", "optico", "autonivelante", "dw088", "dw096", "dewalt"] },
        { "distanciometro", ["medidor", "laser", "dw030", "dw03101", "dw033", "bluetooth", "dewalt"] },
        { "medidor", ["distanciometro", "laser", "dw030", "dw033", "nivel", "dewalt"] },
        { "tstak", ["toughsystem", "almacenaje", "maletin", "caja", "cajon", "dwst", "dwst1", "dewalt"] },
        { "toughsystem", ["tstak", "almacenaje", "caja", "bandeja", "dwst", "dewalt"] },
        { "maletin", ["tstak", "toughsystem", "caja", "estuche", "dwst", "dewalt"] },
        { "caja", ["tstak", "toughsystem", "maletin", "cajon", "almacenaje", "dwst", "dewalt"] },
        { "almacenaje", ["tstak", "toughsystem", "maletin", "caja", "carro", "dwst", "dewalt"] },
        { "broca", ["brocas", "hss", "sds", "madera", "metal", "concreto", "dt", "dewalt"] },
        { "brocas", ["broca", "hss", "sds", "madera", "metal", "concreto", "dt", "dewalt"] },
        { "punta", ["puntas", "atornillar", "flextorq", "dt", "impacto", "dewalt"] },
        { "puntas", ["punta", "atornillar", "flextorq", "dt", "impacto", "dewalt"] },
        { "anclaje", ["anclajes", "fijacion", "quimico", "vinilester", "hormigon", "ac100", "dfm", "dfc", "dewalt"] },
        { "anclajes", ["anclaje", "fijaciones", "quimico", "vinilester", "hormigon", "dfm", "dfc", "dewalt"] },
        { "fijacion", ["fijaciones", "anclaje", "tornillo", "clavo", "dfm", "dwf", "dewalt"] },
        { "fijaciones", ["fijacion", "anclajes", "tornillo", "clavo", "dfm", "dwf", "dewalt"] },
        { "pistola", ["clavadora", "calor", "silicona", "engarzadora", "dcn", "dce", "dewalt"] },
        { "clavadora", ["pistola", "clavos", "dcn680", "dcn692", "framing", "dewalt"] },
        { "cepilladora", ["cepillo", "regruesadora", "dcp580", "dw733", "madera", "dewalt"] },
        { "fresadora", ["ruteadora", "router", "dcw604", "dwe625", "madera", "dewalt"] },
        { "multiherramienta", ["oscilante", "dcs355", "dwe315", "corte", "dewalt"] },
        { "sopladora", ["jardin", "dcmbl", "flexvolt", "xr", "dewalt"] },
        { "motosierra", ["sierra", "poda", "dcm", "flexvolt", "xr", "dewalt"] },
        { "llave", ["impacto", "dcf", "matraca", "trinquete", "dwmt", "dewalt"] },
        { "dcd", ["taladro", "percutor", "atornillador", "xr", "dewalt", "dcd996", "dcd796"] },
        { "dcf", ["impacto", "llave", "atornillador", "xr", "dewalt", "dcf894", "dcf899", "dcf887"] },
        { "dcg", ["amoladora", "esmeriladora", "xr", "flexvolt", "dewalt", "dcg405", "dcg418"] },
        { "dch", ["rotomartillo", "sds", "martillo", "xr", "dewalt", "dch273", "dch133", "dch333"] },
        { "dcs", ["sierra", "circular", "sable", "caladora", "ingletadora", "dewalt", "dcs570", "dcs355"] },
        { "dcb", ["bateria", "cargador", "xr", "flexvolt", "dewalt", "dcb182", "dcb184", "dcb547"] },
        { "dwe", ["amoladora", "taladro", "sierra", "cable", "dewalt", "dwe4257", "dwe575"] },
        { "dwst", ["tstak", "toughsystem", "caja", "almacenaje", "carro", "dewalt", "dwst1"] },
        { "dwht", ["herramienta", "manual", "nivel", "flexometro", "tijera", "alicate", "dewalt"] },
        { "dce", ["laser", "nivel", "verde", "clavo", "hidraulica", "dewalt", "dce089", "dce088"] },

        // Distribución Eléctrica, Protección, Maniobra y Control IEC (General Electric)
        { "ge", ["general electric", "redline", "unibis", "record", "surion", "astat", "af650", "quixtra", "gt25", "cl00", "mc0"] },
        { "general", ["ge", "general electric", "redline", "record", "surion", "astat", "cl00"] },
        { "redline", ["ge", "gt25", "g45", "g60", "g100", "interruptor", "riel din"] },
        { "unibis", ["ge", "epc", "interruptor", "modular", "riel din", "compacto"] },
        { "dms", ["ge", "dg61", "dg", "interruptor", "modular", "riel din"] },
        { "fixorail", ["ge", "fix-o-rail", "caja", "tablero", "montaje", "modular"] },
        { "abaco", ["ge", "caja", "tablero", "montaje", "modular"] },
        { "galax", ["ge", "horario", "temporizador", "classic", "interruptor"] },
        { "recordplus", ["ge", "record", "caja moldeada", "fgn", "fkn", "fd", "fe", "fk"] },
        { "record", ["ge", "recordplus", "record sl", "caja moldeada", "ldb", "lee", "fkn"] },
        { "surion", ["ge", "guardamotor", "gps1", "gps2", "proteccion", "motor"] },
        { "entellipro", ["ge", "rele", "proteccion", "motor", "control"] },
        { "entelliguard", ["ge", "bastidor abierto", "acb", "interruptor", "potencia"] },
        { "astat", ["ge", "arrancador", "suave", "xt", "motor"] },
        { "af6", ["ge", "af60", "af600", "af650", "variador", "frecuencia"] },
        { "af60", ["ge", "af6", "af650", "variador", "frecuencia"] },
        { "af650", ["ge", "af6", "af60", "variador", "frecuencia"] },
        { "af600", ["ge", "af6", "af60", "variador", "frecuencia"] },
        { "p9", ["ge", "pulsanteria", "pulsador", "piloto", "selector", "ba9s"] },
        { "quixtra", ["ge", "armario", "tablero", "baja tension", "630"] },
        { "gt25", ["ge", "redline", "interruptor", "termomagnetico", "25ka"] },
        { "g45", ["ge", "redline", "interruptor", "termomagnetico", "4.5ka"] },
        { "g60", ["ge", "redline", "interruptor", "termomagnetico", "6ka"] },
        { "g100", ["ge", "redline", "interruptor", "termomagnetico", "10ka"] },
        { "horario", ["horarios", "ge", "galax", "classic", "temporizador", "reloj"] },
        { "horarios", ["horario", "ge", "galax", "classic", "temporizador", "reloj"] },
        { "pulsanteria", ["ge", "p9", "pulsador", "piloto", "lampara", "ba9s"] },
        { "minicontactor", ["minicontactores", "ge", "mc0", "m0", "contactor"] },
        { "minicontactores", ["minicontactor", "ge", "mc0", "m0", "contactor"] },
        { "dilos", ["ge", "seccionador", "rotativo", "bajo carga", "fulos"] },
        { "fulos", ["ge", "seccionador", "fusible", "dilos"] },
        { "diferenciales", ["diferencial", "ge", "redline", "unibis", "fuga", "tierra"] },
        { "armario", ["armarios", "ge", "quixtra", "aria", "poliester", "tablero"] },
        { "armarios", ["armario", "ge", "quixtra", "aria", "poliester", "tablero"] },
        { "cl00", ["cl01", "cl02", "cl04", "ge", "contactor", "bobina"] },
        { "cl01", ["cl00", "cl02", "cl04", "ge", "contactor"] },
        { "cl02", ["cl00", "cl01", "cl04", "ge", "contactor"] },
        { "cl04", ["cl00", "cl01", "cl02", "ge", "contactor"] },
        { "ck75", ["ck", "cl", "ge", "contactor", "potencia"] },
        { "mc0", ["ge", "minicontactor", "mc0a", "contactor"] },
        { "nmv", ["ge", "rele", "electronico", "temporizador", "voltaje"] },

        // Conductores Aluminio Desnudo / ACSR y variaciones frecuentes de escritura
        { "desm", ["desn", "desnudo", "acsr", "alum", "aluminio", "cable"] },
        { "desn", ["desnudo", "acsr", "alum", "aluminio", "cable"] },
        { "desnudo", ["desn", "acsr", "alum", "aluminio", "cable"] },
        { "acsr", ["alum", "aluminio", "desn", "desnudo", "cable", "acar"] },
        { "alum", ["aluminio", "desn", "acsr", "acar", "cable"] },
        { "gemelo", ["cable", "conductor", "cord", "2x14", "2x12", "awg"] }
    };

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

        // 1. Paso rápido: Si la consulta es una palabra corta que parece un código exacto (ej: EZ9F34225, LC1D18M7)
        if (cleanQuery.Length >= 4 && !cleanQuery.Contains(' '))
        {
            var exactMatch = await GetProductByExactCodeAsync(cleanQuery);
            if (exactMatch != null)
            {
                results.Add(exactMatch);
                _ = Task.Run(() => RecordSearchTelemetryAsync(results, cleanQuery, customerNumber));
                return results;
            }
        }

        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();

            // 2. Extraer términos significativos filtrando stopwords, limpiando símbolos (#, .) y expandiendo sinónimos
            var splitSeparators = new[] { ' ', ',', '.', ';', '?', '!', '(', ')', '"', '\'', '-', '/', '\\', '#', ':', '+' };
            var cleanedPieces = cleanQuery
                .Split(splitSeparators, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => new string(w.Where(ch => char.IsLetterOrDigit(ch)).ToArray()))
                .Where(w => !string.IsNullOrWhiteSpace(w))
                .ToList();

            var rawTokens = cleanedPieces
                .Where(w => w.Length >= 2 && !SearchStopWords.Contains(w))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();

            var scoringTokens = cleanedPieces
                .Where(w => !SearchStopWords.Contains(w) && (w.Length >= 2 || char.IsDigit(w[0])))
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
                if (SearchSynonyms.TryGetValue(token, out var syns))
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
                        else if (SearchSynonyms.TryGetValue(t, out var syns) &&
                                 syns.Any(s => haystack.Contains(s.ToLowerInvariant(), StringComparison.Ordinal)))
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
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        await pragma.ExecuteNonQueryAsync();
        return connection;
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
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Contacts (CustomerNumber, Name, Company, Channel, Stage, AssignedAdvisor, DealValue, UnreadCount, LastMessage, LastMessageAt)
                VALUES (@CustomerNumber, @Name, 'Cliente WhatsApp Directo', 'whatsapp', 'lead', 'Ing. Kely Pacalla', 0.0, @InitialUnread, @LastMessage, CURRENT_TIMESTAMP)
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
                    s.LastNotifiedAt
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
                DateTime? lastNotified = null;
                if (!reader.IsDBNull(6))
                {
                    var rawDt = reader.GetString(6);
                    if (DateTime.TryParse(rawDt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    {
                        lastNotified = parsed;
                    }
                }
                return new ConversationState(
                    CustomerNumber: customerNumber,
                    BotActive: reader.GetInt32(0) != 0,
                    Priority: reader.GetString(1),
                    Stage: reader.GetString(2),
                    Name: reader.GetString(3),
                    InternalNotes: reader.IsDBNull(4) ? null : reader.GetString(4),
                    HandoffReason: reader.IsDBNull(5) ? null : reader.GetString(5),
                    LastNotifiedAt: lastNotified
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
                INSERT OR IGNORE INTO Contacts (CustomerNumber, Name, Company, Channel, Stage, AssignedAdvisor, DealValue, UnreadCount, LastMessageAt)
                VALUES (@CustomerNumber, @DefaultName, 'Cliente WhatsApp Directo', 'whatsapp', COALESCE(@Stage, 'lead'), 'Ing. Kely Pacalla', 0.0, 0, CURRENT_TIMESTAMP);

                INSERT OR IGNORE INTO ConversationSettings (CustomerNumber, BotActive, Priority, InactivityNudgeSent)
                VALUES (@CustomerNumber, 1, 'normal', 0);

                UPDATE ConversationSettings
                SET InactivityNudgeSent = 0,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE CustomerNumber = @CustomerNumber;

                UPDATE ConversationSettings
                SET BotActive = COALESCE(@BotActive, BotActive),
                    Priority = COALESCE(@Priority, Priority),
                    InternalNotes = COALESCE(@InternalNotes, InternalNotes),
                    HandoffReason = COALESCE(@HandoffReason, HandoffReason),
                    LastNotifiedAt = CASE WHEN @MarkNotified = 1 THEN CURRENT_TIMESTAMP ELSE LastNotifiedAt END,
                    UpdatedAt = CURRENT_TIMESTAMP
                WHERE CustomerNumber = @CustomerNumber;

                UPDATE Contacts
                SET Stage = COALESCE(@Stage, Stage),
                    AssignedAdvisor = 'Ing. Kely Pacalla'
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
                    COALESCE(c.LastMessageAt, '')
                FROM Contacts c
                LEFT JOIN ConversationSettings s ON c.CustomerNumber = s.CustomerNumber
                WHERE COALESCE(s.BotActive, 1) = 0
                   OR c.Stage IN ('quote_requested', 'negotiation')
                   OR COALESCE(s.Priority, 'normal') IN ('high', 'urgent')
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
                    LastMessageAt: reader.GetString(7)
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
        string advisorName,
        string clientRuc,
        string clientCity,
        string clientAddress,
        string? customQuoteNumber = null)
    {
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var tx = await connection.BeginTransactionAsync();

            var prefix = DateTime.UtcNow.AddHours(-5).ToString("yyyyMM");
            var quoteNumber = customQuoteNumber;
            if (string.IsNullOrWhiteSpace(quoteNumber))
            {
                await using var nextCmd = connection.CreateCommand();
                nextCmd.Transaction = (SqliteTransaction)tx;
                nextCmd.CommandText = "SELECT COALESCE(MAX(Id), 0) + 1 FROM Quotations;";
                var nextSeq = Convert.ToInt64(await nextCmd.ExecuteScalarAsync() ?? 1);
                quoteNumber = $"{prefix}{nextSeq:D6}";
            }

            var pdfPath = $"proformas/Cotizacion_{quoteNumber}.pdf";
            await using var insCmd = connection.CreateCommand();
            insCmd.Transaction = (SqliteTransaction)tx;
            insCmd.CommandText = """
                INSERT INTO Quotations (
                    CustomerNumber, CustomerName, TotalAmount, Status, ItemsJson,
                    QuoteNumber, Subtotal, Discount, IvaAmount, PaymentTerms,
                    DeliveryNote, AdvisorName, PdfPath, ClientRuc, ClientCity, ClientAddress, CreatedAt
                )
                VALUES (
                    @CustomerNumber, @CustomerName, @TotalAmount, @Status, @ItemsJson,
                    @QuoteNumber, @Subtotal, @Discount, @IvaAmount, @PaymentTerms,
                    @DeliveryNote, @AdvisorName, @PdfPath, @ClientRuc, @ClientCity, @ClientAddress, CURRENT_TIMESTAMP
                );
                SELECT last_insert_rowid();
            """;
            insCmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            insCmd.Parameters.AddWithValue("@CustomerName", customerName);
            insCmd.Parameters.AddWithValue("@TotalAmount", totalAmount);
            insCmd.Parameters.AddWithValue("@Status", status);
            insCmd.Parameters.AddWithValue("@ItemsJson", itemsJson);
            insCmd.Parameters.AddWithValue("@QuoteNumber", quoteNumber);
            insCmd.Parameters.AddWithValue("@Subtotal", subtotal);
            insCmd.Parameters.AddWithValue("@Discount", discount);
            insCmd.Parameters.AddWithValue("@IvaAmount", ivaAmount);
            insCmd.Parameters.AddWithValue("@PaymentTerms", paymentTerms);
            insCmd.Parameters.AddWithValue("@DeliveryNote", deliveryNote);
            insCmd.Parameters.AddWithValue("@AdvisorName", advisorName);
            insCmd.Parameters.AddWithValue("@PdfPath", pdfPath);
            insCmd.Parameters.AddWithValue("@ClientRuc", clientRuc);
            insCmd.Parameters.AddWithValue("@ClientCity", clientCity);
            insCmd.Parameters.AddWithValue("@ClientAddress", clientAddress);

            var id = Convert.ToInt32(await insCmd.ExecuteScalarAsync() ?? 0);
            await tx.CommitAsync();
            return (id, quoteNumber);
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
                WHERE COALESCE(cs.BotActive, 1) = 1
                  AND COALESCE(cs.InactivityNudgeSent, 0) = 0
                  AND ch.Role = 'model'
                  AND ch.CreatedAt <= datetime('now', '-' || CAST(@MinMinutes AS TEXT) || ' minutes')
                  AND ch.CreatedAt >= datetime('now', '-120 minutes')
                  AND (@Exclude = '' OR ch.CustomerNumber <> @Exclude);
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
    /// Recupera los últimos N mensajes para la ventana de contexto de memoria.
    /// </summary>
    public async Task<List<ChatRecord>> GetRecentHistoryAsync(string customerNumber, int limit = 6)
    {
        var list = new List<ChatRecord>();
        try
        {
            await using var connection = await OpenConnectionAsync();

            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT Role, Message FROM (
                    SELECT Id, Role, Message, CreatedAt
                    FROM ChatHistory
                    WHERE CustomerNumber = @CustomerNumber
                    ORDER BY CreatedAt DESC, Id DESC
                    LIMIT @Limit
                ) sub
                ORDER BY CreatedAt ASC, Id ASC;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", customerNumber);
            cmd.Parameters.AddWithValue("@Limit", limit);
            cmd.Prepare();

            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new ChatRecord(
                    Role: reader.GetString(0),
                    Message: reader.GetString(1)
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
            cmd.CommandText = """
                SELECT
                    Id,
                    COALESCE(QuoteNumber, ''),
                    CustomerNumber,
                    COALESCE(CustomerName, CustomerNumber),
                    COALESCE(Status, 'draft'),
                    COALESCE(ItemsJson, '[]'),
                    COALESCE(Subtotal, 0),
                    COALESCE(Discount, 0),
                    COALESCE(IvaAmount, 0),
                    TotalAmount,
                    COALESCE(PaymentTerms, 'CONTADO'),
                    COALESCE(DeliveryNote, ''),
                    COALESCE(AdvisorName, 'Ing. Kely Pacalla'),
                    COALESCE(ClientRuc, 'N/A'),
                    COALESCE(ClientCity, 'GUAYAQUIL'),
                    COALESCE(ClientAddress, 'N/A'),
                    COALESCE(CreatedAt, '')
                FROM Quotations
                WHERE QuoteNumber = @QuoteNumber
                ORDER BY Id DESC
                LIMIT 1;
            """;
            cmd.Parameters.AddWithValue("@QuoteNumber", quoteNumber.Trim());
            await using var reader = await cmd.ExecuteReaderAsync();
            if (await reader.ReadAsync())
            {
                return new QuotationRecord(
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
                    AdvisorName: reader.GetString(12),
                    ClientRuc: reader.GetString(13),
                    ClientCity: reader.GetString(14),
                    ClientAddress: reader.GetString(15),
                    CreatedAt: reader.GetString(16)
                );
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
            cmd.CommandText = """
                SELECT
                    Id,
                    COALESCE(QuoteNumber, ''),
                    CustomerNumber,
                    COALESCE(CustomerName, CustomerNumber),
                    COALESCE(Status, 'pending_approval'),
                    COALESCE(ItemsJson, '[]'),
                    COALESCE(Subtotal, 0),
                    COALESCE(Discount, 0),
                    COALESCE(IvaAmount, 0),
                    TotalAmount,
                    COALESCE(PaymentTerms, 'CONTADO'),
                    COALESCE(DeliveryNote, ''),
                    COALESCE(AdvisorName, 'Ing. Kely Pacalla'),
                    COALESCE(ClientRuc, 'N/A'),
                    COALESCE(ClientCity, 'GUAYAQUIL'),
                    COALESCE(ClientAddress, 'N/A'),
                    COALESCE(CreatedAt, '')
                FROM Quotations
                WHERE Status = 'pending_approval'
                  AND (@CustomerNumber = '' OR CustomerNumber = @CustomerNumber)
                ORDER BY CreatedAt DESC, Id DESC
                LIMIT @Limit;
            """;
            cmd.Parameters.AddWithValue("@CustomerNumber", (customerNumber ?? string.Empty).Trim());
            cmd.Parameters.AddWithValue("@Limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new QuotationRecord(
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
                    AdvisorName: reader.GetString(12),
                    ClientRuc: reader.GetString(13),
                    ClientCity: reader.GetString(14),
                    ClientAddress: reader.GetString(15),
                    CreatedAt: reader.GetString(16)
                ));
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR PROFORMA PENDIENTES] {ex.Message}");
        }
        return list;
    }

    /// <summary>
    /// Transiciona atómicamente el estado de una proforma (ej. pending_approval -> sent/rejected) para evitar envíos duplicados.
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
        string? deliveryNote = null)
    {
        if (string.IsNullOrWhiteSpace(quoteNumber)) return false;
        try
        {
            await using var connection = await OpenConnectionAsync();
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE Quotations
                SET Status = @NewStatus,
                    Subtotal = COALESCE(@Subtotal, Subtotal),
                    Discount = COALESCE(@Discount, Discount),
                    IvaAmount = COALESCE(@IvaAmount, IvaAmount),
                    TotalAmount = COALESCE(@TotalAmount, TotalAmount),
                    AdvisorName = COALESCE(@AdvisorName, AdvisorName),
                    DeliveryNote = COALESCE(@DeliveryNote, DeliveryNote)
                WHERE QuoteNumber = @QuoteNumber
                  AND Status = @ExpectedStatus;
            """;
            cmd.Parameters.AddWithValue("@NewStatus", newStatus);
            cmd.Parameters.AddWithValue("@ExpectedStatus", expectedStatus);
            cmd.Parameters.AddWithValue("@QuoteNumber", quoteNumber.Trim());
            cmd.Parameters.AddWithValue("@Subtotal", subtotal.HasValue ? subtotal.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@Discount", discount.HasValue ? discount.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@IvaAmount", ivaAmount.HasValue ? ivaAmount.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@TotalAmount", totalAmount.HasValue ? totalAmount.Value : DBNull.Value);
            cmd.Parameters.AddWithValue("@AdvisorName", (object?)advisorName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@DeliveryNote", (object?)deliveryNote ?? DBNull.Value);
            var affected = await cmd.ExecuteNonQueryAsync();
            return affected > 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR PROFORMA TRANSITION] {ex.Message}");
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
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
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
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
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
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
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
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync();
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
}
