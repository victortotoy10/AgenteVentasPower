using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace AgentePower;

public record ProformaItemInput(
    string Code,
    string Name,
    double Quantity,
    double UnitPrice,
    string Unit = "Unid.",
    string Brand = ""
);

public record ProformaRequest(
    string CustomerNumber,
    string CustomerName,
    List<ProformaItemInput> Items,
    string ClientRuc = "N/A",
    string ClientAddress = "N/A",
    string ClientCity = "GUAYAQUIL",
    double DiscountPercent = 0.0,
    double DiscountFixed = 0.0,
    bool IncludeIva = true,
    string DeliveryNote = "TIEMPO DE ENTREGA INMEDIATO",
    string Warranty = "12 MESES",
    string PaymentTerms = "CONTADO",
    string AdvisorName = "Ing. Kely Pacalla",
    string Status = "sent",
    int ValidityDays = 7,
    int Version = 1,
    string? ParentQuoteNumber = null,
    string Origin = "asesor",
    decimal IvaRate = 15m
);

public record ProformaTotals(
    double GrossSubtotal,
    double Discount,
    double Subtotal15,
    double Subtotal5,
    double Subtotal0,
    double Iva15,
    double Iva5,
    double Total,
    double Saldo,
    decimal IvaRate = 15m,
    double IvaAmount = 0.0
);

public record ProformaResult(
    int QuotationId,
    string QuoteNumber,
    ProformaTotals Totals,
    byte[] PdfBytes,
    string FilePath,
    string FileName
);

/// <summary>
/// Motor determinista de generación de Proformas PDF oficiales Power ElectriMK S.A.S. (A4, QuestPDF).
/// Todos los cálculos financieros son ejecutados en C# sin intervención generativa.
/// </summary>
public class ProformaPdfService : IProformaPdfService
{
    private static readonly CultureInfo UsCulture = CultureInfo.GetCultureInfo("en-US");

    static ProformaPdfService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static string FormatIvaRate(decimal rate)
    {
        var clamped = Math.Clamp(rate, 0m, 100m);
        return clamped == Math.Truncate(clamped)
            ? decimal.Truncate(clamped).ToString("0", CultureInfo.InvariantCulture)
            : clamped.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public ProformaTotals CalculateTotals(
        List<ProformaItemInput> items,
        double discountPercent = 0.0,
        double discountFixed = 0.0,
        bool includeIva = true,
        decimal ivaRate = 15m)
    {
        decimal gross = 0m;
        foreach (var it in items)
        {
            var qty = Math.Max(0m, Convert.ToDecimal(it.Quantity));
            var price = Math.Max(0m, Convert.ToDecimal(it.UnitPrice));
            gross += Math.Round(qty * price, 2, MidpointRounding.AwayFromZero);
        }
        gross = Math.Round(gross, 2, MidpointRounding.AwayFromZero);

        var pct = Math.Clamp(Convert.ToDecimal(discountPercent), 0m, 100m);
        var pctDiscount = Math.Round(gross * (pct / 100m), 2, MidpointRounding.AwayFromZero);
        var fixedDisc = Math.Max(0m, Convert.ToDecimal(discountFixed));
        var totalDiscount = Math.Min(gross, Math.Round(pctDiscount + fixedDisc, 2, MidpointRounding.AwayFromZero));

        var safeIvaRate = Math.Clamp(ivaRate, 0m, 100m);
        var netBase = Math.Max(0m, Math.Round(gross - totalDiscount, 2, MidpointRounding.AwayFromZero));
        var ivaAmount = includeIva
            ? Math.Round(netBase * (safeIvaRate / 100m), 2, MidpointRounding.AwayFromZero)
            : 0m;
        var total = Math.Round(netBase + ivaAmount, 2, MidpointRounding.AwayFromZero);

        var effectiveTax = includeIva && safeIvaRate > 0m;
        var sub5 = effectiveTax && safeIvaRate == 5m ? (double)netBase : 0.0;
        var iva5 = effectiveTax && safeIvaRate == 5m ? (double)ivaAmount : 0.0;
        var subTax = effectiveTax && safeIvaRate != 5m ? (double)netBase : 0.0;
        var ivaTax = effectiveTax && safeIvaRate != 5m ? (double)ivaAmount : 0.0;
        var sub0 = !effectiveTax ? (double)netBase : 0.0;

        return new ProformaTotals(
            GrossSubtotal: (double)gross,
            Discount: (double)totalDiscount,
            Subtotal15: subTax,
            Subtotal5: sub5,
            Subtotal0: sub0,
            Iva15: ivaTax,
            Iva5: iva5,
            Total: (double)total,
            Saldo: (double)total,
            IvaRate: safeIvaRate,
            IvaAmount: (double)ivaAmount
        );
    }

    public (byte[] PdfBytes, string FilePath, string FileName) GeneratePdf(
        ProformaRequest req,
        string quoteNumber,
        ProformaTotals totals)
    {
        var logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "logo-mk-proforma.png");
        byte[]? logoBytes = File.Exists(logoPath) ? File.ReadAllBytes(logoPath) : null;

        var issueDate = DateTime.UtcNow.AddHours(-5).ToString("dd/MM/yyyy");
        var clientPhone = string.IsNullOrWhiteSpace(req.CustomerNumber) ? "N/A" : req.CustomerNumber;
        var clientName = string.IsNullOrWhiteSpace(req.CustomerName) ? clientPhone : req.CustomerName;
        var clientRuc = string.IsNullOrWhiteSpace(req.ClientRuc) ? "N/A" : req.ClientRuc;
        var clientAddr = string.IsNullOrWhiteSpace(req.ClientAddress) ? "N/A" : req.ClientAddress;
        var clientCity = string.IsNullOrWhiteSpace(req.ClientCity) ? "GUAYAQUIL" : req.ClientCity;

        var document = Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.MarginTop(26);
                page.MarginBottom(28);
                page.MarginHorizontal(26);
                page.DefaultTextStyle(x => x.FontFamily("DejaVu Sans", "Arial", "Liberation Sans").FontSize(8.8f).FontColor("#1A1A1A"));

                page.Content().Column(col =>
                {
                    col.Spacing(14);

                    // Cabecera superior: Izquierda Empresa / Derecha Cotización + Cliente
                    col.Item().Row(row =>
                    {
                        row.RelativeItem(1).PaddingRight(10).Column(left =>
                        {
                            if (logoBytes != null)
                            {
                                left.Item().Height(74).AlignLeft().Image(logoBytes).FitArea();
                            }
                            else
                            {
                                left.Item().Height(50).Text("MK POWER ELECTRIMK S.A.S.").Bold().FontSize(14);
                            }

                            left.Item().PaddingTop(8).Background("#EFEFEF").Padding(10).Column(info =>
                            {
                                info.Spacing(3);
                                info.Item().Text(t =>
                                {
                                    t.Span("Nombre comercial: ").Bold();
                                    t.Span("POWER ELECTRIMK S.A.S.");
                                });
                                info.Item().Text(t =>
                                {
                                    t.Span("Razón Social: ").Bold();
                                    t.Span("POWER ELECTRIMK S.A.S.");
                                });
                                info.Item().Text(t =>
                                {
                                    t.Span("RUC/CI: ").Bold();
                                    t.Span("0993400509001");
                                });
                                info.Item().Text(t =>
                                {
                                    t.Span("Dirección: ").Bold();
                                    t.Span("GUAYAS / GUAYAQUIL / VERGELES 8VO CALLEJON SOLAR 15 Y 23A NE.");
                                });
                                info.Item().Text(t =>
                                {
                                    t.Span("Correo: ").Bold();
                                    t.Span("powerelectrikmk@gmail.com");
                                });
                                info.Item().Text(t =>
                                {
                                    t.Span("Teléfono: ").Bold();
                                    t.Span("0979345829");
                                });
                            });
                        });

                        row.RelativeItem(1).PaddingLeft(10).Column(right =>
                        {
                            right.Item().PaddingBottom(6).Row(hdr =>
                            {
                                hdr.RelativeItem().Text("COTIZACION:").Bold().FontSize(12.5f);
                                hdr.AutoItem().Text($"No. {quoteNumber}").Bold().FontSize(12.5f);
                            });

                            right.Item().Background("#EFEFEF").Padding(10).Column(cl =>
                            {
                                cl.Spacing(2.5f);
                                AddClientField(cl, "Cliente:", clientName);
                                AddClientField(cl, "CI/RUC:", clientRuc);
                                AddClientField(cl, "Dirección:", clientAddr);
                                AddClientField(cl, "Teléfono:", clientPhone);
                                AddClientField(cl, "Ciudad:", clientCity);
                                AddClientField(cl, "Fecha Emisión:", issueDate);
                            });
                        });
                    });

                    // Tabla de ítems
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.ConstantColumn(26);
                            cols.RelativeColumn(5.2f);
                            cols.ConstantColumn(72);
                            cols.ConstantColumn(70);
                            cols.ConstantColumn(70);
                        });

                        table.Header(header =>
                        {
                            header.Cell().Element(HeaderCellStyle).AlignCenter().Text("#").Bold();
                            header.Cell().Element(HeaderCellStyle).AlignLeft().Text("Item").Bold();
                            header.Cell().Element(HeaderCellStyle).AlignRight().Text("Cantidad").Bold();
                            header.Cell().Element(HeaderCellStyle).AlignRight().Text("Precio").Bold();
                            header.Cell().Element(HeaderCellStyle).AlignRight().Text("Subtotal").Bold();
                        });

                        for (int i = 0; i < req.Items.Count; i++)
                        {
                            var it = req.Items[i];
                            var qty = Math.Max(0.0, it.Quantity);
                            var price = Math.Max(0.0, it.UnitPrice);
                            var lineSub = Math.Round(qty * price, 2, MidpointRounding.AwayFromZero);
                            var unitLbl = string.IsNullOrWhiteSpace(it.Unit) ? "Unid." : it.Unit;
                            var bg = i % 2 == 1 ? "#FAFAFA" : "#FFFFFF";

                            var itemLabel = string.IsNullOrWhiteSpace(it.Code)
                                ? it.Name
                                : (it.Name.Contains(it.Code, StringComparison.OrdinalIgnoreCase) ? it.Name : $"{it.Name} - {it.Code}");

                            var isDraftUnpriced = price <= 0.0 &&
                                (string.Equals(req.Status, "pending_approval", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(req.Status, "draft", StringComparison.OrdinalIgnoreCase));

                            table.Cell().Element(c => BodyCellStyle(c, bg)).AlignCenter().Text((i + 1).ToString());
                            table.Cell().Element(c => BodyCellStyle(c, bg)).AlignLeft().Text(itemLabel);
                            table.Cell().Element(c => BodyCellStyle(c, bg)).AlignRight().Text($"{qty.ToString("0.00", UsCulture)} {unitLbl}");
                            table.Cell().Element(c => BodyCellStyle(c, bg)).AlignRight().Text(isDraftUnpriced ? "Por definir" : $"${price.ToString("0.0000", UsCulture)}");
                            table.Cell().Element(c => BodyCellStyle(c, bg)).AlignRight().Text(isDraftUnpriced ? "Por definir" : $"${lineSub.ToString("#,##0.00", UsCulture)}");
                        }
                    });

                    // Bloques inferiores: Información Adicional + Totales financieros
                    col.Item().PaddingTop(6).Row(row =>
                    {
                        row.RelativeItem(1.35f).PaddingRight(12).Background("#F7F7F7").Padding(10).Column(info =>
                        {
                            info.Spacing(4);
                            info.Item().PaddingBottom(4).Text("Información Adicional").Bold().FontSize(9.5f);
                            var validDays = Math.Clamp(req.ValidityDays, 1, 90);
                            var validUntilStr = DateTime.UtcNow.AddHours(-5).AddDays(validDays).ToString("dd/MM/yyyy");
                            AddPairRow(info, "Descripción:", string.IsNullOrWhiteSpace(req.DeliveryNote) ? "TIEMPO DE ENTREGA INMEDIATO" : req.DeliveryNote);
                            AddPairRow(info, "Validez:", $"{validDays} DÍAS (HASTA {validUntilStr})");
                            AddPairRow(info, "Garantía:", string.IsNullOrWhiteSpace(req.Warranty) ? "12 MESES" : req.Warranty);
                            AddPairRow(info, "Forma de Pago:", string.IsNullOrWhiteSpace(req.PaymentTerms) ? "CONTADO" : req.PaymentTerms);
                            AddPairRow(info, "Usuario:", string.IsNullOrWhiteSpace(req.AdvisorName) ? "Ing. Kely Pacalla" : req.AdvisorName);
                            if (req.Version > 1 && !string.IsNullOrWhiteSpace(req.ParentQuoteNumber))
                            {
                                AddPairRow(info, "Revisión:", $"v{req.Version} (reemplaza #{req.ParentQuoteNumber})");
                            }
                        });

                        row.RelativeItem(1f).PaddingLeft(6).Table(totTable =>
                        {
                            totTable.ColumnsDefinition(cols =>
                            {
                                cols.RelativeColumn(1.2f);
                                cols.RelativeColumn(1f);
                            });

                            void AddTotalLine(string label, double value, string bg, bool bold = false)
                            {
                                totTable.Cell().Background(bg).BorderBottom(0.5f).BorderColor("#E5E5E5").PaddingVertical(3.5f).PaddingHorizontal(6)
                                    .Text(t => { var s = t.Span(label); if (bold) s.Bold(); });
                                totTable.Cell().Background(bg).BorderBottom(0.5f).BorderColor("#E5E5E5").PaddingVertical(3.5f).PaddingHorizontal(6)
                                    .AlignRight().Text(t => { var s = t.Span($"${value.ToString("#,##0.00", UsCulture)}"); if (bold) s.Bold(); });
                            }

                            var effectiveRate = req.IncludeIva ? Math.Clamp(totals.IvaRate, 0m, 100m) : 0m;
                            var rateText = FormatIvaRate(effectiveRate);
                            var netBase = Math.Max(0.0, Math.Round(totals.GrossSubtotal - totals.Discount, 2, MidpointRounding.AwayFromZero));

                            AddTotalLine("Descuento:", totals.Discount, "#EBEBEB");
                            if (effectiveRate > 0m)
                            {
                                AddTotalLine($"Subtotal ({rateText}%):", netBase, "#FFFFFF");
                                AddTotalLine("Subtotal 0%:", 0.0, "#F5F5F5");
                                AddTotalLine($"IVA ({rateText}%):", totals.IvaAmount, "#FFFFFF");
                            }
                            else
                            {
                                AddTotalLine("Subtotal 0%:", netBase, "#FFFFFF");
                                AddTotalLine("IVA (0%):", 0.0, "#F5F5F5");
                            }
                            AddTotalLine("Total:", totals.Total, "#EBEBEB", bold: true);
                            AddTotalLine("Saldo:", totals.Saldo, "#FFFFFF", bold: true);
                        });
                    });

                    col.Item().PaddingTop(28).Text("Atentamente,").FontSize(9.5f);
                });
            });
        });

        var pdfBytes = document.GeneratePdf();
        var dir = Path.Combine(AppContext.BaseDirectory, "proformas");
        Directory.CreateDirectory(dir);
        var fileName = $"Cotizacion_{quoteNumber}.pdf";
        var filePath = Path.Combine(dir, fileName);
        File.WriteAllBytes(filePath, pdfBytes);

        return (pdfBytes, filePath, fileName);
    }

    private static IContainer HeaderCellStyle(IContainer container) =>
        container.Background("#D9D9D9").BorderBottom(1).BorderColor("#BDBDBD").PaddingVertical(5).PaddingHorizontal(6);

    private static IContainer BodyCellStyle(IContainer container, string bg) =>
        container.Background(bg).BorderBottom(0.5f).BorderColor("#E0E0E0").PaddingVertical(5).PaddingHorizontal(6);

    private static void AddClientField(ColumnDescriptor col, string label, string value)
    {
        col.Item().Text(label).Bold().FontSize(8.2f);
        col.Item().PaddingBottom(2).Text(value).FontSize(8.5f);
    }

    private static void AddPairRow(ColumnDescriptor col, string label, string value)
    {
        col.Item().Row(r =>
        {
            r.ConstantItem(84).Text(label).Bold().FontSize(8.3f);
            r.RelativeItem().Text(value).FontSize(8.3f);
        });
    }
}
