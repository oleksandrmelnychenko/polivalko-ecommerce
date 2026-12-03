using PoliValko.Ordering.Features.Shop;

namespace PoliValko.UnitTests.Ordering;

public sealed class BankTransferSettingsTests
{
    [Theory]
    [InlineData("ua21 322313 00000 26007 233566001", true)]
    [InlineData("UA223223130000026007233566001", false)]
    [InlineData("PL213223130000026007233566001", false)]
    [InlineData("UA21322313000002600723356600", false)]
    [InlineData("NOT-A-BANK-ACCOUNT", false)]
    [InlineData(null, false)]
    public void Only_valid_Ukrainian_accounts_are_offered_or_displayed(string? iban, bool expected)
    {
        var settings = new BankTransferSettingsDto(true, "Тестовий отримувач", null, iban, null, null);
        BankTransferSettingsStore.IsReady(settings).ShouldBe(expected);
        var details = BankTransferSettingsStore.BuildDetails(settings, "QA-1");
        (details is not null).ShouldBe(expected);
        if (expected) details!.Iban.ShouldBe("UA213223130000026007233566001");
    }
}
