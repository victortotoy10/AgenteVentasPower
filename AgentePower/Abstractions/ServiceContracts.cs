namespace AgentePower;

// =========================================================================
// Contratos segregados (ISP / DIP) para desacoplar persistencia, canales y lógica
// =========================================================================

public interface ICatalogStore
{
    Task<ProductRecord?> GetProductByExactCodeAsync(string code);
    Task<ProductRecord?> GetProductByCodeAsync(string code);
    Task<List<ProductRecord>> SearchProductsAsync(string query, int limit = 5, string? customerNumber = null);
    Task<(long TotalSkus, long PricedSkus)> GetCatalogStatsAsync();
    Task RecordSearchTelemetryAsync(IEnumerable<ProductRecord> products, string queryTerm, string? customerNumber);
    Task<List<Dictionary<string, object>>> GetTopDemandedProductsAsync(int limit = 10);
    Task<List<Dictionary<string, object>>> GetBrandDemandSummaryAsync();
    Task<List<Dictionary<string, object>>> GetFamilyDemandSummaryAsync();
}

public interface IConversationStore
{
    Task<bool> TryMarkMessageProcessedAsync(string messageId, string customerNumber);
    Task UpsertContactOnIncomingMessageAsync(string customerNumber, string? profileName, string messagePreview, bool incrementUnread = true);
    Task UpdateContactLastMessageAsync(string customerNumber, string messagePreview, bool resetUnread = false);
    Task EnrichContactProfileNonDestructiveAsync(string customerNumber, string? company, string? clientRuc, string? clientCity);
    Task UpdateContactDealValueAsync(string customerNumber, double totalAmount);
    Task UpdateContactOutcomeAsync(string customerNumber, string stage, double? dealValue = null, string? lostReason = null);
    Task AdvanceStageIfEarlierAsync(string customerNumber, string targetStage);
    Task<ConversationState> GetConversationStateAsync(string customerNumber);
    Task SetConversationStateAsync(
        string customerNumber,
        bool? botActive = null,
        string? priority = null,
        string? stage = null,
        string? internalNotes = null,
        string? handoffReason = null,
        bool markNotified = false);
    Task<List<PendingLeadInfo>> GetPendingHandoffLeadsAsync(int limit = 10);
    Task<string?> ResolveCustomerNumberAsync(string inputNumber);
    Task<bool> ContactExistsAsync(string customerNumber);
    Task<List<string>> GetInactiveBotSessionsAsync(int inactivityMinutes, string? excludeNumber = null);
    Task MarkInactivityNudgeSentAsync(string customerNumber);
    Task<DateTime?> GetLastCustomerMessageAtAsync(string customerNumber);
    Task<ConversationState> StartNewSessionAsync(string customerNumber, string reason = "manual");
    Task<ConversationState> EnsureActiveSessionIdAsync(string customerNumber);
    Task SaveMessageAsync(string customerNumber, string role, string message, string? mediaUrl = null, string? mediaType = null);
    Task<List<ChatRecord>> GetRecentHistoryAsync(string customerNumber, int limit = 6, long? afterMessageId = null, long? beforeOrEqualMessageId = null);
}

public interface IAdvisorStore
{
    Task<AdvisorProfile?> GetAuthorizedAdvisorAsync(string phoneNumber);
    Task<List<AdvisorProfile>> GetActiveAdvisorsAsync();
    Task<List<string>> ResolveAlertRecipientsAsync(string? assignedAdvisorName = null);
    Task CreateInAppNotificationAsync(
        int? recipientUserId,
        string? recipientRole,
        string type,
        string customerNumber,
        string title,
        string body,
        string? payloadJson = null);
    Task RecordCommandAuditAsync(
        string advisorPhone,
        string advisorName,
        string advisorRole,
        string command,
        string rawText,
        string? targetCustomer,
        string? quoteNumber,
        bool success,
        string resultSummary);
}

public interface IQuotationStore
{
    Task<(int Id, string QuoteNumber)> CreateQuotationRecordAsync(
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
        string? sessionId = null);

    Task<QuotationRecord?> GetQuotationByNumberAsync(string quoteNumber);
    Task<QuotationRecord?> GetLatestQuotationForCustomerAsync(string customerNumber);
    Task<List<QuotationRecord>> GetRecentQuotationsForCustomerAsync(string customerNumber, int limit = 5);
    Task<List<QuotationRecord>> GetPendingApprovalQuotationsAsync(string? customerNumber = null, int limit = 20);
    Task<List<QuotationRecord>> GetActiveSentQuotationsAsync(string? customerNumber = null, int limit = 20);
    Task<bool> TryTransitionQuotationStatusAsync(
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
        string? reasonNote = null);
    Task<QuotationCancelStoreResult> CancelQuotationAsync(
        string quoteNumber,
        string reasonCode,
        string? reasonNote,
        string actorType,
        string actorName);
    Task<List<QuotationStatusHistoryRecord>> GetQuotationStatusHistoryByNumberAsync(string quoteNumber);
    Task<Dictionary<int, QuotationStatusHistoryRecord>> GetLatestStatusHistoryMapAsync(IEnumerable<int> quotationIds);
    Task<bool> UpdatePendingDraftAsync(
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
        double? ivaRate = null);
    Task<int> ExpireOverdueQuotationsAsync();
    Task<double> RecalculateOpenDealValueAsync(string customerNumber);
}

public interface IWhatsAppClient
{
    Task<(byte[]? Bytes, string? MimeType)> DownloadMediaAsync(string mediaId);
    Task<bool> SendTextAsync(string recipientPhone, string text);
    Task<bool> SendTemplateAsync(string recipientPhone, string templateName, string languageCode, string clientName, string customerNumber, string summary, string crmLink);
    Task<bool> SendTemplateAsync(string recipientPhone, string templateName, string languageCode, IReadOnlyList<string> bodyParams);
    Task<string?> UploadMediaAsync(byte[] fileBytes, string fileName, string mimeType);
    Task<bool> SendDocumentAsync(string recipientPhone, byte[] documentBytes, string fileName, string? caption = null, string mimeType = "application/pdf");
    Task<bool> SendImageAsync(string recipientPhone, byte[] imageBytes, string fileName, string mimeType, string? caption = null);
}

public interface IMediaStorageService
{
    string NormalizeMimeType(string? rawMime);
    string ResolveSafeExtension(string? originalFilename, string cleanMime);
    string GetContentTypeFromExtension(string ext);
    Task<(string? Url, string? CleanMime)> SaveMediaToDiskAsync(byte[] bytes, string? mimeType, string? preferredId, string? originalFilename = null);
    bool TryResolveSafeMediaPath(string folder, string filename, out string fullPath, out string contentType);
}

public interface IAiAgentService
{
    Task<string> AskGeminiAsync(
        string customerNumber,
        string customerText,
        byte[]? mediaBytes = null,
        string? mediaMimeType = null,
        string? extractedDocumentText = null,
        string? savedMediaUrl = null,
        string? savedMediaType = null);

    Task<(string Action, string? ReplyText)> GenerateResumeReplyAsync(string customerNumber, bool forceFollowup);
}

public interface ISecurityService
{
    string GenerateCanaryToken();
    bool IsCustomerBlocked(string customerNumber);
    SecurityInputResult ValidateInput(string customerNumber, string userText);
    SecurityOutputResult ValidateOutput(string customerNumber, string llmResponse, string canaryToken);
    SecurityDocumentResult ValidatePdfDocument(string fileName, byte[] fileBytes);
    SecurityDocumentResult ValidateAndExtractSpreadsheet(string fileName, byte[] fileBytes, string? mimeType = null);
}

public interface IProformaPdfService
{
    ProformaTotals CalculateTotals(List<ProformaItemInput> items, double discountPercent = 0.0, double discountFixed = 0.0, bool includeIva = true, decimal ivaRate = 15m);
    (byte[] PdfBytes, string FilePath, string FileName) GeneratePdf(ProformaRequest req, string quoteNumber, ProformaTotals totals);
}
