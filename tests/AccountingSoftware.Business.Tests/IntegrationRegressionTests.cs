using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

/// <summary>Regressions for engine defects found by the interactive UI tests.</summary>
public class IntegrationRegressionTests : TestBook
{
    private Invoice Draft(OwnerRef owner, Account account, string? number = null)
    {
        var inv = Biz.NewInvoice(owner);
        if (number is not null) inv.Number = number;
        Biz.AddEntry(inv, "Work", 1, 100, account);
        return inv;
    }

    [Fact]
    public void A_typed_document_number_cannot_repeat_one_of_the_same_sequence()
    {
        var acme = NewCustomer("Acme");
        var other = NewCustomer("Other");
        var first = Biz.Save(Draft(acme.Ref, Sales, "INV-7"));

        var duplicate = Draft(other.Ref, Sales, "INV-7");
        var ex = Assert.Throws<AccountingException>(() => Biz.Save(duplicate));
        Assert.Equal(ErrorCode.Duplicate, ex.Code);
        Assert.Contains("Another document already has the number INV-7", ex.Message);
        Assert.DoesNotContain(Biz.Invoices, i => i.Id == duplicate.Id);
        Assert.Single(Biz.Invoices);

        // posting an unsaved document with a taken number is refused as well and nothing is posted
        Assert.Throws<AccountingException>(() => Biz.Post(duplicate, new PostRequest { PostAccount = Receivable, PostDate = D(6, 1) }));
        Assert.True(Receivable.Balance.IsZero);

        // the same document can be saved again, and renumbering it onto a taken number is refused
        first.Notes = "changed";
        Biz.Save(first);
        var second = Biz.Save(Draft(other.Ref, Sales));
        string assigned = second.Number;
        second.Number = "INV-7";
        Assert.Throws<AccountingException>(() => Biz.Save(second));
        second.Number = assigned;
        Biz.Save(second);
    }

    [Fact]
    public void Customer_documents_vendor_documents_and_vouchers_number_independently()
    {
        var customer = NewCustomer();
        var vendor = NewVendor();
        var employee = NewEmployee();

        Biz.Save(Draft(customer.Ref, Sales, "000042"));
        Biz.Save(Draft(vendor.Ref, Supplies, "000042"));           // a bill may carry the number an invoice has
        Biz.Save(Draft(employee.Ref, Travel, "000042"));
        Assert.Equal(3, Biz.Invoices.Count(i => i.Number == "000042"));

        Assert.Throws<AccountingException>(() => Biz.Save(Draft(vendor.Ref, Supplies, "000042")));

        // a deleted document frees its number
        var bill = Biz.Invoices.Single(i => i.Owner!.Type == OwnerType.Vendor);
        Biz.Delete(bill);
        Biz.Save(Draft(vendor.Ref, Supplies, "000042"));
    }
}
