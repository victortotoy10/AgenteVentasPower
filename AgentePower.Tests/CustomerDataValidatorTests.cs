using AgentePower;
using AgentePower.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AgentePower.Tests;

public class CustomerDataValidatorTests
{
    [Fact]
    public void ValidateEcuadorId_ValidCedulaAndRucNatural_Pass()
    {
        var ced = CustomerDataValidator.ValidateEcuadorId("1710034065");
        Assert.True(ced.IsValid);
        Assert.Equal("1710034065", ced.NormalizedValue);
        Assert.Equal("cédula", ced.DocumentKind);

        var cedWithDash = CustomerDataValidator.ValidateEcuadorId("171003406-5");
        Assert.True(cedWithDash.IsValid);
        Assert.Equal("1710034065", cedWithDash.NormalizedValue);

        var rucNat = CustomerDataValidator.ValidateEcuadorId("1710034065001");
        Assert.True(rucNat.IsValid);
        Assert.Equal("1710034065001", rucNat.NormalizedValue);
        Assert.Equal("RUC persona natural", rucNat.DocumentKind);
    }

    [Theory]
    [InlineData("0912345678")]     // dígito verificador falso
    [InlineData("091234567")]      // 9 dígitos
    [InlineData("09123456789")]    // 11 dígitos
    [InlineData("9910034065")]     // provincia inválida
    [InlineData("1710034065000")]  // establecimiento 000
    [InlineData("1770034065001")]  // tercer dígito 7 inválido en RUC
    public void ValidateEcuadorId_InvalidValues_Fail(string raw)
    {
        var res = CustomerDataValidator.ValidateEcuadorId(raw);
        Assert.False(res.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(res.ErrorReason));
    }

    [Fact]
    public void ValidateEcuadorId_PublicAndCorporateRuc_Mod11MismatchReturnsWarning()
    {
        var corp = CustomerDataValidator.ValidateEcuadorId("0990000000001");
        Assert.True(corp.IsValid);
        Assert.Equal("RUC societario", corp.DocumentKind);
        Assert.False(string.IsNullOrWhiteSpace(corp.Warning));

        var pub = CustomerDataValidator.ValidateEcuadorId("1760000000001");
        Assert.True(pub.IsValid);
        Assert.Equal("RUC público", pub.DocumentKind);
        Assert.False(string.IsNullOrWhiteSpace(pub.Warning));
    }

    [Fact]
    public void ValidateEmail_ValidAndInvalid()
    {
        var ok = CustomerDataValidator.ValidateEmail("  Compras@Empresa.EC ");
        Assert.True(ok.IsValid);
        Assert.Equal("compras@empresa.ec", ok.NormalizedValue);

        Assert.False(CustomerDataValidator.ValidateEmail("juan@gmail").IsValid);
        Assert.False(CustomerDataValidator.ValidateEmail("maria@@test.com").IsValid);
        Assert.False(CustomerDataValidator.ValidateEmail("a@b..c").IsValid);
    }

    [Fact]
    public void InspectCustomerMessage_DetectsInvalidIdAndEmail_WithoutFalsePositives()
    {
        var withKeyword = CustomerDataValidator.InspectCustomerMessage("mi cédula es 091234567");
        Assert.Single(withKeyword.InvalidIdNotes);
        Assert.Contains("9 dígitos", withKeyword.InvalidIdNotes[0]);

        var afterPrompt = CustomerDataValidator.InspectCustomerMessage("0912345678", aiAskedForId: true);
        Assert.Single(afterPrompt.InvalidIdNotes);

        var badEmail = CustomerDataValidator.InspectCustomerMessage("mi correo es ventas@empresa.");
        Assert.Single(badEmail.InvalidEmailNotes);

        // Sin falsos positivos con celular, cantidades ni códigos técnicos
        var phone = CustomerDataValidator.InspectCustomerMessage("mi celular es 0991234567", aiAskedForId: false);
        Assert.False(phone.HasIssues);

        var qty = CustomerDataValidator.InspectCustomerMessage("necesito 500 metros de cable", aiAskedForId: false);
        Assert.False(qty.HasIssues);

        var code = CustomerDataValidator.InspectCustomerMessage("cotizar breaker 3VA1116-3ED36", aiAskedForId: false);
        Assert.False(code.HasIssues);
    }

    [Fact]
    public async Task EnrichContactProfileNonDestructiveAsync_RejectsInvalidAndFixesCorruptExistingRuc()
    {
        var tempDbPath = Path.Combine(Path.GetTempPath(), $"pemk_validator_{Guid.NewGuid():N}.db");
        try
        {
            var db = new DatabaseService(tempDbPath);
            const string customer = "593999000777";
            await db.UpsertContactOnIncomingMessageAsync(customer, "Cliente Prueba", "Hola", false);

            // 1. No guarda una cédula inválida en Contacts.ClientRuc
            await db.EnrichContactProfileNonDestructiveAsync(customer, "Empresa X", "0912345678", "GUAYAQUIL");
            var state1 = await db.GetConversationStateAsync(customer);
            Assert.Equal(string.Empty, state1.ClientRuc);

            // 2. Si previamente quedó un valor corrupto en BD, una cédula válida lo corrige
            await using (var conn = new SqliteConnection($"Data Source={tempDbPath}"))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE Contacts SET ClientRuc = '091234567' WHERE CustomerNumber = @Num;";
                cmd.Parameters.AddWithValue("@Num", customer);
                await cmd.ExecuteNonQueryAsync();
            }

            await db.EnrichContactProfileNonDestructiveAsync(customer, null, "1710034065", null);
            var state2 = await db.GetConversationStateAsync(customer);
            Assert.Equal("1710034065", state2.ClientRuc);

            // 3. No sobrescribe una cédula válida existente con otra distinta
            await db.EnrichContactProfileNonDestructiveAsync(customer, null, "1710034065001", null);
            var state3 = await db.GetConversationStateAsync(customer);
            Assert.Equal("1710034065", state3.ClientRuc);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var p = tempDbPath + suffix;
                if (File.Exists(p))
                {
                    try { File.Delete(p); } catch { }
                }
            }
        }
    }
}
