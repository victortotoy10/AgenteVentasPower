using System.Text.Json.Serialization;

namespace AgentePower;

// =========================================================================
// Modelos DTO (Data Transfer Objects) para WhatsApp Cloud API y Endpoints CRM
// =========================================================================
public record WebhookWorkItem(
    WhatsAppMessage Message,
    string? ProfileName
);

public record QuotationActionResult(
    bool Success,
    string Message,
    double TotalAmount = 0,
    string DispatchStatus = "",
    int StatusCode = 200
);

public record WhatsAppWebhookPayload(
    [property: JsonPropertyName("object")] string? Object,
    [property: JsonPropertyName("entry")] List<WhatsAppEntry>? Entry
);

public record WhatsAppEntry(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("changes")] List<WhatsAppChange>? Changes
);

public record WhatsAppChange(
    [property: JsonPropertyName("value")] WhatsAppValue? Value,
    [property: JsonPropertyName("field")] string? Field
);

public record WhatsAppValue(
    [property: JsonPropertyName("messaging_product")] string? MessagingProduct,
    [property: JsonPropertyName("contacts")] List<WhatsAppContact>? Contacts,
    [property: JsonPropertyName("messages")] List<WhatsAppMessage>? Messages,
    [property: JsonPropertyName("statuses")] List<WhatsAppStatus>? Statuses
);

public record WhatsAppStatus(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("status")] string? Status,
    [property: JsonPropertyName("timestamp")] string? Timestamp,
    [property: JsonPropertyName("recipient_id")] string? RecipientId,
    [property: JsonPropertyName("errors")] List<WhatsAppStatusError>? Errors
);

public record WhatsAppStatusError(
    [property: JsonPropertyName("code")] int Code,
    [property: JsonPropertyName("title")] string? Title,
    [property: JsonPropertyName("message")] string? Message
);

public record WhatsAppContact(
    [property: JsonPropertyName("profile")] WhatsAppProfile? Profile,
    [property: JsonPropertyName("wa_id")] string? WaId
);

public record WhatsAppProfile(
    [property: JsonPropertyName("name")] string? Name
);

public record WhatsAppMessage(
    [property: JsonPropertyName("from")] string? From,
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("timestamp")] string? Timestamp,
    [property: JsonPropertyName("type")] string? Type,
    [property: JsonPropertyName("text")] WhatsAppText? Text,
    [property: JsonPropertyName("image")] WhatsAppImage? Image,
    [property: JsonPropertyName("audio")] WhatsAppAudio? Audio,
    [property: JsonPropertyName("document")] WhatsAppDocument? Document
);

public record WhatsAppText(
    [property: JsonPropertyName("body")] string? Body
);

public record WhatsAppImage(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("mime_type")] string? MimeType,
    [property: JsonPropertyName("sha256")] string? Sha256,
    [property: JsonPropertyName("caption")] string? Caption
);

public record WhatsAppAudio(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("mime_type")] string? MimeType,
    [property: JsonPropertyName("voice")] bool? Voice
);

public record WhatsAppDocument(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("mime_type")] string? MimeType,
    [property: JsonPropertyName("sha256")] string? Sha256,
    [property: JsonPropertyName("filename")] string? Filename,
    [property: JsonPropertyName("caption")] string? Caption
);

public record QuotationApprovalApiPayload(
    [property: JsonPropertyName("discountPercent")] double? DiscountPercent,
    [property: JsonPropertyName("deliveryNote")] string? DeliveryNote,
    [property: JsonPropertyName("ivaRate")] decimal? IvaRate = null,
    [property: JsonPropertyName("advisorName")] string? AdvisorName = null,
    [property: JsonPropertyName("actorType")] string? ActorType = null
);

public record QuotationCancelApiPayload(
    [property: JsonPropertyName("reasonCode")] string? ReasonCode = null,
    [property: JsonPropertyName("reasonNote")] string? ReasonNote = null,
    [property: JsonPropertyName("advisorName")] string? AdvisorName = null,
    [property: JsonPropertyName("actorType")] string? ActorType = null
);

public record ResumeBotApiPayload(
    [property: JsonPropertyName("forceFollowup")] bool ForceFollowup = false
);

public record AssignmentNotificationApiPayload(
    [property: JsonPropertyName("advisorPhone")] string? AdvisorPhone,
    [property: JsonPropertyName("advisorName")] string? AdvisorName,
    [property: JsonPropertyName("clientName")] string? ClientName,
    [property: JsonPropertyName("customerNumber")] string? CustomerNumber,
    [property: JsonPropertyName("summary")] string? Summary,
    [property: JsonPropertyName("crmLink")] string? CrmLink
);

public record ProformaApiItem(
    [property: JsonPropertyName("code")] string? Code,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("quantity")] double Quantity,
    [property: JsonPropertyName("unitPrice")] double UnitPrice,
    [property: JsonPropertyName("unit")] string? Unit,
    [property: JsonPropertyName("brand")] string? Brand
);

public record ProformaApiPayload(
    [property: JsonPropertyName("customerNumber")] string? CustomerNumber,
    [property: JsonPropertyName("customerName")] string? CustomerName,
    [property: JsonPropertyName("items")] List<ProformaApiItem>? Items,
    [property: JsonPropertyName("clientRuc")] string? ClientRuc,
    [property: JsonPropertyName("clientAddress")] string? ClientAddress,
    [property: JsonPropertyName("clientCity")] string? ClientCity,
    [property: JsonPropertyName("discountPercent")] double? DiscountPercent,
    [property: JsonPropertyName("discountFixed")] double? DiscountFixed,
    [property: JsonPropertyName("includeIva")] bool? IncludeIva,
    [property: JsonPropertyName("deliveryNote")] string? DeliveryNote,
    [property: JsonPropertyName("warranty")] string? Warranty,
    [property: JsonPropertyName("paymentTerms")] string? PaymentTerms,
    [property: JsonPropertyName("advisorName")] string? AdvisorName,
    [property: JsonPropertyName("validityDays")] int? ValidityDays = null,
    [property: JsonPropertyName("parentQuoteNumber")] string? ParentQuoteNumber = null,
    [property: JsonPropertyName("quoteNumber")] string? QuoteNumber = null,
    [property: JsonPropertyName("ivaRate")] decimal? IvaRate = null,
    [property: JsonPropertyName("actorType")] string? ActorType = null
)
{
    public ProformaRequest ToProformaRequest(string status) => new(
        CustomerNumber: (CustomerNumber ?? "").Trim(),
        CustomerName: (CustomerName ?? CustomerNumber ?? "Cliente").Trim(),
        Items: (Items ?? []).Select(i => new ProformaItemInput(
            Code: (i.Code ?? "").Trim(),
            Name: (i.Name ?? i.Code ?? "Producto eléctrico").Trim(),
            Quantity: i.Quantity > 0 ? i.Quantity : 1,
            UnitPrice: i.UnitPrice >= 0 ? i.UnitPrice : 0,
            Unit: string.IsNullOrWhiteSpace(i.Unit) ? "Unid." : i.Unit.Trim(),
            Brand: (i.Brand ?? "").Trim()
        )).ToList(),
        ClientRuc: string.IsNullOrWhiteSpace(ClientRuc) ? "N/A" : ClientRuc.Trim(),
        ClientAddress: string.IsNullOrWhiteSpace(ClientAddress) ? "N/A" : ClientAddress.Trim(),
        ClientCity: string.IsNullOrWhiteSpace(ClientCity) ? "GUAYAQUIL" : ClientCity.Trim(),
        DiscountPercent: DiscountPercent ?? 0.0,
        DiscountFixed: DiscountFixed ?? 0.0,
        IncludeIva: IncludeIva ?? true,
        DeliveryNote: string.IsNullOrWhiteSpace(DeliveryNote) ? "TIEMPO DE ENTREGA INMEDIATO" : DeliveryNote.Trim(),
        Warranty: string.IsNullOrWhiteSpace(Warranty) ? "12 MESES" : Warranty.Trim(),
        PaymentTerms: string.IsNullOrWhiteSpace(PaymentTerms) ? "CONTADO" : PaymentTerms.Trim(),
        AdvisorName: string.IsNullOrWhiteSpace(AdvisorName)
            ? (string.Equals(status, "pendiente", StringComparison.OrdinalIgnoreCase) ? null : "Kely Pacalla")
            : AdvisorName.Trim(),
        Status: status,
        ValidityDays: ValidityDays is > 0 ? Math.Clamp(ValidityDays.Value, 1, 90) : 7,
        ParentQuoteNumber: string.IsNullOrWhiteSpace(ParentQuoteNumber) ? null : ParentQuoteNumber.Trim(),
        IvaRate: Math.Clamp(IvaRate ?? 15m, 0m, 100m),
        ActorType: string.IsNullOrWhiteSpace(ActorType) ? "advisor" : ActorType.Trim()
    );
}
