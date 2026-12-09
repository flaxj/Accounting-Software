using AccountingSoftware.Core;

namespace AccountingSoftware.Business.Tests;

public class EntryCalculatorTests
{
    private static readonly Guid Vat = Guid.NewGuid(), City = Guid.NewGuid();
    private static List<TaxTableEntry> Table(params (Guid Account, AmountType Type, Rational Amount)[] e) =>
        e.Select(x => new TaxTableEntry { AccountId = x.Account, Type = x.Type, Amount = x.Amount }).ToList();
    private static readonly List<TaxTableEntry> Vat10 = Table((Vat, AmountType.Percent, 10));

    [Fact]
    public void Without_tax_or_discount_value_is_quantity_times_price()
    {
        var v = EntryCalculator.Compute(3, 12.5m, null, taxIncluded: true, 0, AmountType.Percent, DiscountHow.PreTax);
        Assert.Equal((Rational)37.5m, v.Value);
        Assert.Equal(Rational.Zero, v.DiscountValue);
        Assert.Empty(v.Taxes);
        Assert.Equal((Rational)12.5m, v.NetPrice);
    }

    [Fact]
    public void Pretax_discount_reduces_the_tax_base()
    {
        var v = EntryCalculator.Compute(2, 100, Vat10, false, 10, AmountType.Percent, DiscountHow.PreTax);
        Assert.Equal(new Rational(20), v.DiscountValue);
        Assert.Equal(new Rational(180), v.Value);
        Assert.Equal(new Rational(18), v.TaxTotal);
    }

    [Fact]
    public void Sametime_discount_leaves_the_tax_base_alone()
    {
        var v = EntryCalculator.Compute(2, 100, Vat10, false, 10, AmountType.Percent, DiscountHow.SameTime);
        Assert.Equal(new Rational(20), v.DiscountValue);
        Assert.Equal(new Rational(180), v.Value);
        Assert.Equal(new Rational(20), v.TaxTotal);
    }

    [Fact]
    public void Posttax_discount_is_computed_on_the_amount_including_tax()
    {
        var v = EntryCalculator.Compute(2, 100, Vat10, false, 10, AmountType.Percent, DiscountHow.PostTax);
        Assert.Equal(new Rational(22), v.DiscountValue);
        Assert.Equal(new Rational(178), v.Value);
        Assert.Equal(new Rational(20), v.TaxTotal);
    }

    [Fact]
    public void Value_discount_is_taken_as_given_in_every_mode()
    {
        foreach (var how in new[] { DiscountHow.PreTax, DiscountHow.SameTime, DiscountHow.PostTax })
        {
            var v = EntryCalculator.Compute(2, 100, Vat10, false, 15, AmountType.Value, how);
            Assert.Equal(new Rational(15), v.DiscountValue);
            Assert.Equal(new Rational(185), v.Value);
            Assert.Equal(how == DiscountHow.PreTax ? (Rational)18.5m : new Rational(20), v.TaxTotal);
        }
    }

    [Fact]
    public void Tax_included_price_is_split_exactly()
    {
        var v = EntryCalculator.Compute(1, 110, Vat10, true, 0, AmountType.Percent, DiscountHow.PreTax);
        Assert.Equal(new Rational(100), v.Value);
        Assert.Equal(new Rational(10), v.TaxTotal);
        Assert.Equal(new Rational(100), v.NetPrice);

        var third = EntryCalculator.Compute(3, 100, Table((Vat, AmountType.Percent, 7)), true, 0, AmountType.Percent, DiscountHow.PreTax);
        Assert.Equal(new Rational(30000, 107), third.Value);                 // exact, no rounding inside
        Assert.Equal(new Rational(300), third.Value + third.TaxTotal);       // value + taxes = amount payable
        Assert.Equal(new Rational(10000, 107), third.NetPrice);
    }

    [Fact]
    public void Tax_included_with_value_and_percent_entries()
    {
        var v = EntryCalculator.Compute(2, 58, Table((Vat, AmountType.Percent, 10), (City, AmountType.Value, 6)), true, 0, AmountType.Percent, DiscountHow.PreTax);
        Assert.Equal(new Rational(100), v.Value);            // (116 - 6) / 1.1
        Assert.Equal(new Rational(10), v.Taxes.Single(t => t.AccountId == Vat).Amount);
        Assert.Equal(new Rational(6), v.Taxes.Single(t => t.AccountId == City).Amount);   // once per line, not per unit
        Assert.Equal(new Rational(50), v.NetPrice);
    }

    [Fact]
    public void Tax_included_with_zero_quantity_keeps_the_entered_price()
    {
        var v = EntryCalculator.Compute(0, 110, Vat10, true, 0, AmountType.Percent, DiscountHow.PreTax);
        Assert.Equal(Rational.Zero, v.Value);
        Assert.Equal(new Rational(110), v.NetPrice);
    }

    [Fact]
    public void Entries_for_the_same_account_are_merged()
    {
        var v = EntryCalculator.Compute(1, 100, Table((Vat, AmountType.Percent, 10), (Vat, AmountType.Value, 2)), false, 0, AmountType.Percent, DiscountHow.PreTax);
        Assert.Equal(new Rational(12), Assert.Single(v.Taxes).Amount);
    }
}
