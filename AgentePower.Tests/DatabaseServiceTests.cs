using AgentePower;
using Xunit;

namespace AgentePower.Tests;

public class DatabaseServiceTests : IDisposable
{
    private readonly string _tempDbPath;
    private readonly string? _prevAdvisorNumber;
    private readonly DatabaseService _db;

    public DatabaseServiceTests()
    {
        _prevAdvisorNumber = Environment.GetEnvironmentVariable("ADVISOR_WHATSAPP_NUMBER");
        Environment.SetEnvironmentVariable("ADVISOR_WHATSAPP_NUMBER", "593999000200");
        _tempDbPath = Path.Combine(Path.GetTempPath(), $"pemk_test_{Guid.NewGuid():N}.db");
        // Inicialización real sobre BD SQLite 100% vacía (valida cierre de BUG-010)
        _db = new DatabaseService(_tempDbPath);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ADVISOR_WHATSAPP_NUMBER", _prevAdvisorNumber);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var p = _tempDbPath + suffix;
            if (File.Exists(p))
            {
                try { File.Delete(p); } catch { }
            }
        }
    }

    [Fact(DisplayName = "CU-001-EE-1-PP-2: Busqueda exacta y FTS5 BM25 encuentran productos reales del catalogo")]
    public async Task SearchAndExactLookup_FindsSeededProducts()
    {
        var exact = await _db.GetProductByCodeAsync("A9F74116");
        Assert.NotNull(exact);
        Assert.Equal("Schneider Electric", exact!.Brand);

        var hits = await _db.SearchProductsAsync("breaker 16A Schneider", limit: 5, customerNumber: "593999000100");
        Assert.NotEmpty(hits);
        Assert.Contains(hits, p => p.Code == "A9F74116");
    }

    [Fact(DisplayName = "CU-007-EE-2-PP-1: Busqueda de codigo inexistente retorna coleccion vacia sin excepcion")]
    public async Task SearchNonExistentCode_ReturnsEmpty()
    {
        var exact = await _db.GetProductByCodeAsync("ZX-99999-NOEXISTE");
        Assert.Null(exact);

        var hits = await _db.SearchProductsAsync("ZX99999NOEXISTE", limit: 5);
        Assert.Empty(hits);
    }

    [Fact(DisplayName = "CU-001-EE-1-PP-6: Deduplicacion idempotente wamid evita doble procesamiento")]
    public async Task TryMarkMessageProcessedAsync_IsIdempotent()
    {
        const string wamid = "wamid.HBgMNTkzOTgxNzE2OTI1FQIAERgSMTIz";
        Assert.True(await _db.TryMarkMessageProcessedAsync(wamid, "593999000100"));
        Assert.False(await _db.TryMarkMessageProcessedAsync(wamid, "593999000100"));
    }

    [Fact(DisplayName = "CU-004-EE-1-PP-2: Ciclo de vida 3 estados (pendiente -> aprobado -> anulado) y trazabilidad inmutable")]
    public async Task QuotationThreeStateLifecycle_RecordsHistoryAndUpdatesDealValue()
    {
        await _db.UpsertContactOnIncomingMessageAsync("593999000100", "Constructora Norte", "Cotizacion", true);

        var (qid, quoteNo) = await _db.CreateQuotationRecordAsync(
            customerNumber: "593999000100",
            customerName: "Constructora Norte",
            status: "pendiente",
            itemsJson: "[{\"code\":\"A9F74116\",\"name\":\"Breaker\",\"quantity\":2,\"unitPrice\":10.0,\"unit\":\"Unid.\"}]",
            subtotal: 20.0,
            discount: 0.0,
            ivaAmount: 3.0,
            totalAmount: 23.0,
            paymentTerms: "CONTADO",
            deliveryNote: "INMEDIATO",
            advisorName: null,
            clientRuc: "0993400509001",
            clientCity: "GUAYAQUIL",
            clientAddress: "N/A",
            origin: "sistema",
            actorType: "ia");

        Assert.True(qid > 0);
        var approved = await _db.TryTransitionQuotationStatusAsync(
            quoteNumber: quoteNo,
            expectedStatus: "pendiente",
            newStatus: "aprobado",
            advisorName: "Kely Pacalla",
            actorType: "advisor",
            actorName: "Kely Pacalla");
        Assert.True(approved);

        // Segunda transicion desde 'pendiente' debe fallar (proteccion de concurrencia)
        Assert.False(await _db.TryTransitionQuotationStatusAsync(quoteNo, "pendiente", "aprobado"));

        var openDeal = await _db.RecalculateOpenDealValueAsync("593999000100");
        Assert.Equal(23.0, openDeal);

        var cancel = await _db.CancelQuotationAsync(quoteNo, "client_not_interested", "Cliente pospuso obra", "advisor", "Kely Pacalla");
        Assert.True(cancel.Success);

        var history = await _db.GetQuotationStatusHistoryByNumberAsync(quoteNo);
        Assert.Equal(3, history.Count);
        Assert.Equal("anulado", history[0].ToStatus);
        Assert.Equal("client_not_interested", history[0].ReasonCode);
    }

    [Fact(DisplayName = "CU-012-EE-1-PP-1: Expiracion automatica anula proformas vencidas y recalcula DealValue")]
    public async Task ExpireOverdueQuotationsAsync_CancelsExpiredAndRefreshesDeal()
    {
        await _db.UpsertContactOnIncomingMessageAsync("593999000199", "Cliente Demo", "Hola", true);
        var (_, quoteNo) = await _db.CreateQuotationRecordAsync(
            customerNumber: "593999000199",
            customerName: "Cliente Demo",
            status: "aprobado",
            itemsJson: "[{\"code\":\"A9F74116\",\"name\":\"Breaker\",\"quantity\":1,\"unitPrice\":100.0,\"unit\":\"Unid.\"}]",
            subtotal: 100.0,
            discount: 0.0,
            ivaAmount: 15.0,
            totalAmount: 115.0,
            paymentTerms: "CONTADO",
            deliveryNote: "INMEDIATO",
            advisorName: "Kely Pacalla",
            clientRuc: "0993400509001",
            clientCity: "GUAYAQUIL",
            clientAddress: "N/A");

        // Forzar ValidUntil al pasado
        await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE Quotations SET ValidUntil = '2025-01-01 00:00:00' WHERE QuoteNumber = @No;";
            cmd.Parameters.AddWithValue("@No", quoteNo);
            await cmd.ExecuteNonQueryAsync();
        }

        var expiredCount = await _db.ExpireOverdueQuotationsAsync();
        Assert.Equal(1, expiredCount);

        var updated = await _db.GetQuotationByNumberAsync(quoteNo);
        Assert.Equal("anulado", updated!.Status);

        var deal = await _db.RecalculateOpenDealValueAsync("593999000199");
        Assert.Equal(0.0, deal);
    }

    [Fact(DisplayName = "CU-006-EE-1-PP-1: Control de asesores autorizados y auditoria en CommandAuditLog")]
    public async Task AdvisorAuthorizationAndAudit_PersistsCorrectly()
    {
        var unknown = await _db.GetAuthorizedAdvisorAsync("593900000000");
        Assert.Null(unknown);

        var primary = await _db.GetAuthorizedAdvisorAsync("593999000200");
        Assert.NotNull(primary);
        Assert.True(primary!.IsActive);

        await _db.RecordCommandAuditAsync(primary.PhoneNumber, primary.Name, primary.Role, "/ver", "/ver 202612000001", "593999000100", "202612000001", true, "OK");
    }

    [Fact(DisplayName = "CU-010-EE-1-PP-1: Telemetria de demanda usa CustomerUuid seudonimizado (LOPDP)")]
    public async Task RecordSearchTelemetryAsync_StoresPseudonymousUuid()
    {
        var product = await _db.GetProductByCodeAsync("A9F74116");
        Assert.NotNull(product);

        await _db.RecordSearchTelemetryAsync(new[] { product! }, "breaker 16A", "593999000100");
        var top = await _db.GetTopDemandedProductsAsync(5);
        Assert.NotEmpty(top);

        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT CustomerUuid FROM ProductSearchAnalytics LIMIT 1;";
        var uuid = cmd.ExecuteScalar()?.ToString();
        Assert.False(string.IsNullOrWhiteSpace(uuid));
        Assert.DoesNotContain("593999000100", uuid!);
    }

    [Fact(DisplayName = "CU-006-EE-1-PP-2: ResolveAlertRecipientsAsync resuelve multiples asesores activos desde BD e ignora inactivos")]
    public async Task ResolveAlertRecipientsAsync_ResolvesActiveMultiAdvisorsAndIgnoresInactive()
    {
        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                DELETE FROM Advisors;
                INSERT INTO Advisors (PhoneNumber, Name, Role, MaxDiscountPercent, IsActive) VALUES
                    ('593999000200', 'Supervisora Demo', 'supervisor', 50.0, 1),
                    ('593999000300', 'Asesor Demo', 'advisor', 20.0, 1),
                    ('593999000400', 'Asesor Inactivo', 'advisor', 20.0, 0);
            """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Asignado a advisor activo -> notifica SOLO al asignado (gerente conserva visibilidad en CRM)
        var assignedAdvisor = await _db.ResolveAlertRecipientsAsync("Asesor Demo");
        Assert.Equal(new[] { "593999000300" }, assignedAdvisor);

        // Sin asignar -> notifica SOLO a supervisora (nunca a asesores comerciales)
        var unassigned = await _db.ResolveAlertRecipientsAsync("");
        Assert.Equal(new[] { "593999000200" }, unassigned);
        var unassignedNull = await _db.ResolveAlertRecipientsAsync(null);
        Assert.Equal(new[] { "593999000200" }, unassignedNull);

        // Asignado a nombre sin teléfono en BD -> escala a supervisora
        var noPhoneAdvisor = await _db.ResolveAlertRecipientsAsync("Asesor Sin Telefono");
        Assert.Equal(new[] { "593999000200" }, noPhoneAdvisor);

        // Asignado a supervisora -> no duplica número
        var assignedSupervisor = await _db.ResolveAlertRecipientsAsync("Supervisora Demo");
        Assert.Equal(new[] { "593999000200" }, assignedSupervisor);

        // Todos inactivos -> fallback a variable de entorno ADVISOR_WHATSAPP_NUMBER (593999000200 en constructor de prueba)
        await using (var disableCmd = conn.CreateCommand())
        {
            disableCmd.CommandText = "UPDATE Advisors SET IsActive = 0;";
            await disableCmd.ExecuteNonQueryAsync();
        }

        var fallbackRecipients = await _db.ResolveAlertRecipientsAsync("Asesor Demo");
        Assert.Equal(new[] { "593999000200" }, fallbackRecipients);
    }

    [Fact(DisplayName = "CU-006-EE-1-PP-3: Cliente nuevo inicia sin asignar y mensajes posteriores preservan asignacion")]
    public async Task UpsertContactOnIncomingMessageAsync_StartsUnassignedAndPreservesAssignedAdvisor()
    {
        const string newPhone = "593999000500";
        await _db.UpsertContactOnIncomingMessageAsync(newPhone, "Cliente Nuevo", "Hola quiero cotizar", true);

        var initialState = await _db.GetConversationStateAsync(newPhone);
        Assert.Equal(string.Empty, initialState.AssignedAdvisor);
        Assert.Null(initialState.AssignedAdvisorId);

        // Simular asignación por Gerencia
        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE Contacts SET AssignedAdvisor = 'Asesor Demo', AssignedAdvisorId = 42 WHERE CustomerNumber = @Num;";
            cmd.Parameters.AddWithValue("@Num", newPhone);
            await cmd.ExecuteNonQueryAsync();
        }

        // El cliente vuelve a escribir -> no debe borrar ni alterar la asignación
        await _db.UpsertContactOnIncomingMessageAsync(newPhone, "Otro Nombre", "Sigo interesado", true);
        var updatedState = await _db.GetConversationStateAsync(newPhone);
        Assert.Equal("Asesor Demo", updatedState.AssignedAdvisor);
        Assert.Equal(42, updatedState.AssignedAdvisorId);
    }

    [Fact(DisplayName = "CU-006-EE-1-PP-4: StartNewSessionAsync crea contacto nuevo sin asignar y preserva asignacion existente")]
    public async Task StartNewSessionAsync_CreatesNewContactUnassigned_AndPreservesExistingAssignment()
    {
        const string newPhone = "593999000600";
        var initialState = await _db.StartNewSessionAsync(newPhone, "test-new");
        Assert.Equal(string.Empty, initialState.AssignedAdvisor);
        Assert.Null(initialState.AssignedAdvisorId);

        // Asignar contacto a un asesor
        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "UPDATE Contacts SET AssignedAdvisor = 'Asesor Uno', AssignedAdvisorId = 7 WHERE CustomerNumber = @Num;";
            cmd.Parameters.AddWithValue("@Num", newPhone);
            await cmd.ExecuteNonQueryAsync();
        }

        // Reiniciar sesión no debe sobrescribir la asignación existente
        var afterResetState = await _db.StartNewSessionAsync(newPhone, "test-existing");
        Assert.Equal("Asesor Uno", afterResetState.AssignedAdvisor);
        Assert.Equal(7, afterResetState.AssignedAdvisorId);
    }

    [Fact(DisplayName = "CU-006-EE-1-PP-5: EnrichContactProfileNonDestructiveAsync rellena solo vacios y preserva ediciones")]
    public async Task EnrichContactProfileNonDestructiveAsync_FillsOnlyEmptyFields_AndPreservesManualEdits()
    {
        const string phone = "593999000701";
        await _db.UpsertContactOnIncomingMessageAsync(phone, "Cliente Demo", "Hola", true);

        // Rellena RUC y Ciudad vacíos, ignora placeholder en Company
        await _db.EnrichContactProfileNonDestructiveAsync(phone, "POR DEFINIR", "0990001112001", "Guayaquil");
        var state1 = await _db.GetConversationStateAsync(phone);
        Assert.Equal("0990001112001", state1.ClientRuc);
        Assert.Equal("Guayaquil", state1.ClientCity);

        // Intenta sobrescribir RUC/Ciudad ya existentes y rellenar Company vacío
        await _db.EnrichContactProfileNonDestructiveAsync(phone, "Empresa Demo S.A.", "1790002223001", "Quito");
        var state2 = await _db.GetConversationStateAsync(phone);
        Assert.Equal("0990001112001", state2.ClientRuc);
        Assert.Equal("Guayaquil", state2.ClientCity);

        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Company FROM Contacts WHERE CustomerNumber = @Num;";
        cmd.Parameters.AddWithValue("@Num", phone);
        Assert.Equal("Empresa Demo S.A.", (string?)await cmd.ExecuteScalarAsync());
    }

    [Fact(DisplayName = "CU-006-EE-1-PP-6: CreateInAppNotificationAsync deduplica notificaciones no leidas de proforma pendiente")]
    public async Task CreateInAppNotificationAsync_DeduplicatesUnreadPendingQuotation()
    {
        const string phone = "593999000702";
        await _db.CreateInAppNotificationAsync(
            recipientUserId: 99,
            recipientRole: null,
            type: "pending_quotation",
            customerNumber: phone,
            title: "Proforma pendiente #202612000999",
            body: "Versión inicial");

        await _db.CreateInAppNotificationAsync(
            recipientUserId: 99,
            recipientRole: null,
            type: "pending_quotation",
            customerNumber: phone,
            title: "Proforma pendiente #202612000999",
            body: "Versión actualizada");

        await using var conn = new Microsoft.Data.Sqlite.SqliteConnection(_db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*), MAX(Body) FROM CrmNotifications WHERE RecipientUserId = 99 AND CustomerNumber = @Num AND Type = 'pending_quotation';";
        cmd.Parameters.AddWithValue("@Num", phone);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal(1L, reader.GetInt64(0));
        Assert.Equal("Versión actualizada", reader.GetString(1));
    }
}
