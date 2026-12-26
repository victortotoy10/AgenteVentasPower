using AgentePower;
using Xunit;

namespace AgentePower.Tests;

public class ProformaPdfServiceTests
{
    private readonly ProformaPdfService _service = new();

    [Fact(DisplayName = "CU-003-EE-1-PP-1: Calcula subtotal, descuento 10% e IVA 15% con redondeo AwayFromZero")]
    public void CalculateTotals_WithDiscountAndIva15_ReturnsExactDeterministicTotals()
    {
        var items = new List<ProformaItemInput>
        {
            new("FDA-015", "Funda sellada 2 pulgadas USA", 20, 13.70, "Mts.", "Power ElectriMK")
        };

        var totals = _service.CalculateTotals(items, discountPercent: 10.0, discountFixed: 0.0, includeIva: true, ivaRate: 15m);

        Assert.Equal(274.00, totals.GrossSubtotal);
        Assert.Equal(27.40, totals.Discount);
        Assert.Equal(246.60, totals.Subtotal15);
        Assert.Equal(36.99, totals.IvaAmount);
        Assert.Equal(283.59, totals.Total);
        Assert.Equal(283.59, totals.Saldo);
    }

    [Fact(DisplayName = "CU-003-EE-1-PP-2: Calcula proforma sin IVA (0%) y tarifa diferenciada IVA 5%")]
    public void CalculateTotals_Iva0AndIva5_HandlesTaxRatesDeterministically()
    {
        var items = new List<ProformaItemInput>
        {
            new("A9F74116", "Breaker Acti9 1P 16A", 5, 12.50, "Unid.", "Schneider Electric")
        };

        var noIva = _service.CalculateTotals(items, includeIva: false, ivaRate: 0m);
        Assert.Equal(62.50, noIva.Subtotal0);
        Assert.Equal(0.0, noIva.IvaAmount);
        Assert.Equal(62.50, noIva.Total);

        var iva5 = _service.CalculateTotals(items, includeIva: true, ivaRate: 5m);
        Assert.Equal(62.50, iva5.Subtotal5);
        Assert.Equal(3.13, iva5.Iva5);
        Assert.Equal(65.63, iva5.Total);
    }

    [Fact(DisplayName = "CU-003-EE-1-PP-3: Descuento fijo mayor al bruto nunca produce total negativo")]
    public void CalculateTotals_DiscountExceedingGross_ClampsAtZero()
    {
        var items = new List<ProformaItemInput>
        {
            new("EZ9F34225", "Breaker Easy9 2P 25A", 1, 10.00, "Unid.", "Schneider Electric")
        };

        var totals = _service.CalculateTotals(items, discountPercent: 0.0, discountFixed: 999.00, includeIva: true, ivaRate: 15m);
        Assert.Equal(10.00, totals.GrossSubtotal);
        Assert.Equal(10.00, totals.Discount);
        Assert.Equal(0.00, totals.Total);
    }

    [Fact(DisplayName = "CU-003-EE-1-PP-4: Genera archivo PDF real valido (%PDF-) con QuestPDF")]
    public void GeneratePdf_ValidRequest_CreatesPdfWithValidHeader()
    {
        var items = new List<ProformaItemInput>
        {
            new("A9F74116", "Breaker Acti9 1P 16A", 2, 12.50, "Unid.", "Schneider Electric")
        };
        var req = new ProformaRequest(
            CustomerNumber: "593999000100",
            CustomerName: "Constructora Norte",
            Items: items,
            ClientRuc: "0993400509001",
            ClientCity: "GUAYAQUIL",
            Status: "aprobado",
            ValidityDays: 7,
            IvaRate: 15m);
        var totals = _service.CalculateTotals(items, includeIva: true, ivaRate: 15m);
        var quoteNo = $"TEST{DateTime.UtcNow:HHmmss}";

        var (pdfBytes, filePath, fileName) = _service.GeneratePdf(req, quoteNo, totals);
        try
        {
            Assert.NotNull(pdfBytes);
            Assert.True(pdfBytes.Length > 1000);
            Assert.Equal((byte)'%', pdfBytes[0]);
            Assert.Equal((byte)'P', pdfBytes[1]);
            Assert.Equal((byte)'D', pdfBytes[2]);
            Assert.Equal((byte)'F', pdfBytes[3]);
            Assert.Equal($"Cotizacion_{quoteNo}.pdf", fileName);
            Assert.True(File.Exists(filePath));
        }
        finally
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
    }

    [Fact(DisplayName = "CU-004-EE-1-PP-1: FormatIvaRate formatea tasas enteras y decimales limpiamente")]
    public void FormatIvaRate_FormatsCorrectly()
    {
        Assert.Equal("15", ProformaPdfService.FormatIvaRate(15m));
        Assert.Equal("0", ProformaPdfService.FormatIvaRate(0m));
        Assert.Equal("5.5", ProformaPdfService.FormatIvaRate(5.5m));
    }
}
