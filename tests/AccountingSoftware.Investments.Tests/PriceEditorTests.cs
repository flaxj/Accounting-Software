using AccountingSoftware.Core;

namespace AccountingSoftware.Investments.Tests;

public class PriceEditorTests : InvestTestBase
{
    private readonly PriceEditor _editor;

    public PriceEditorTests() => _editor = new PriceEditor(Book);

    [Fact]
    public void save_validates_and_asks_before_replacing()
    {
        var invalid = _editor.Save(new PriceEntry(null, null, D(1, 5), 0));
        Assert.Equal(PriceSaveStatus.Invalid, invalid.Status);
        Assert.Equal(3, invalid.Errors!.Count);
        Assert.Equal(PriceSaveStatus.Invalid, _editor.Save(new PriceEntry(Usd, Usd, D(1, 5), 1)).Status);
        Assert.Equal(PriceSaveStatus.Invalid, _editor.Save(new PriceEntry(Usd, Acme, D(1, 5), 1)).Status);

        var saved = _editor.Save(new PriceEntry(Acme, Usd, D(1, 5), R(10.25m)));
        Assert.Equal(PriceSaveStatus.Saved, saved.Status);
        Assert.Equal(PriceSource.EditDialog, saved.Price!.Source);
        Assert.Equal("last", saved.Price.Type);
        Assert.Equal(D(1, 5), saved.Price.Date);

        var clash = _editor.Save(new PriceEntry(Acme, Usd, D(1, 5), 11));
        Assert.Equal(PriceSaveStatus.NeedsConfirmation, clash.Status);
        Assert.Same(saved.Price, clash.Existing);
        Assert.Single(Book.Prices.GetPrices(Acme, Usd));

        var replaced = _editor.Save(new PriceEntry(Acme, Usd, D(1, 5), 11, Type: "nav"), replaceExisting: true);
        Assert.Equal(PriceSaveStatus.Saved, replaced.Status);
        var only = Assert.Single(Book.Prices.GetPrices(Acme, Usd));
        Assert.Equal(R(11), only.Value);
        Assert.Equal("nav", only.Type);
        Assert.Same(only, _editor.FindSameDay(Acme, Usd, D(1, 5)));
        Assert.Null(_editor.FindSameDay(Acme, Usd, D(1, 6)));
        Assert.Contains("nav", PriceEditor.PriceTypes);
    }

    [Fact]
    public void replace_edits_a_price_in_place_or_moves_it()
    {
        var a = _editor.Save(new PriceEntry(Acme, Usd, D(1, 5), 10)).Price!;
        var b = _editor.Save(new PriceEntry(Acme, Usd, D(1, 6), 11)).Price!;

        var edited = _editor.Replace(a, new PriceEntry(Acme, Usd, D(1, 5), R(10.5m)));
        Assert.Equal(PriceSaveStatus.Saved, edited.Status);       // same day: no confirmation needed for itself
        Assert.Equal(2, Book.Prices.GetPrices(Acme, Usd).Count);

        var moved = _editor.Replace(edited.Price!, new PriceEntry(Acme, Usd, D(1, 6), 12));
        Assert.Equal(PriceSaveStatus.NeedsConfirmation, moved.Status);
        Assert.Same(b, moved.Existing);
        moved = _editor.Replace(edited.Price!, new PriceEntry(Acme, Usd, D(1, 6), 12), replaceExisting: true);
        Assert.Equal(PriceSaveStatus.Saved, moved.Status);
        Assert.Equal(R(12), Assert.Single(Book.Prices.GetPrices(Acme, Usd)).Value);

        Assert.True(_editor.Delete(moved.Price!));
        Assert.Empty(Book.Prices.All);
    }

    [Fact]
    public void normalize_value_limits_the_denominator()
    {
        Assert.Equal(new Rational(1, 3), PriceEditor.NormalizeValue(new Rational(1, 3), Acme, Usd));       // small denominators stay exact
        var rounded = PriceEditor.NormalizeValue(new Rational(1234567, 10_000_000), Acme, Usd);          // USD fraction 100 x 10000
        Assert.Equal(new Rational(123457, 1_000_000), rounded);
        var exact = PriceEditor.NormalizeValue(new Rational(1050, 100), Acme, Usd);
        Assert.Equal(R(10.5m), exact);
        Assert.Equal(2, (int)exact.Denominator);
    }

    [Fact]
    public void remove_old_and_tree_and_bulk_delete()
    {
        for (int day = 1; day <= 28; day++) Book.Prices.Add(Acme, Usd, D(1, day), 10 + day, PriceSource.Quote);
        Book.Prices.Add(Acme, Usd, D(3, 1), 50, PriceSource.UserPrice);
        var eur = Book.Commodities.Currency("EUR");
        Book.Prices.Add(eur, Usd, D(3, 1), R(1.1m));

        var tree = _editor.GetPriceTree();
        Assert.Equal(new[] { "CURRENCY", "NASDAQ" }, tree.Select(n => n.Namespace));
        Assert.Equal(29, tree[1].Commodities.Single().Prices.Count);
        Assert.Equal(D(3, 1), tree[1].Commodities.Single().Prices[0].Date);

        int removed = _editor.RemoveOld(new[] { Acme }, D(2, 1), PriceRemoveSource.Quote, PriceRemoveKeep.LastMonthly);
        Assert.Equal(27, removed);
        Assert.Equal(2, Book.Prices.GetPrices(Acme, Usd).Count);
        Assert.Contains(Book.Prices.GetPrices(Acme, Usd), p => p.Date == D(1, 28));

        Assert.Equal(0, _editor.RemoveOld(null, D(6, 1), PriceRemoveSource.Quote, PriceRemoveKeep.LastMonthly));
        Assert.Equal(2, _editor.RemoveOld(null, D(6, 1), PriceRemoveSource.User, PriceRemoveKeep.None));
        Assert.Equal(1, _editor.Delete(Book.Prices.All.ToList()));
        Assert.Empty(Book.Prices.All);
    }

    [Fact]
    public void commodity_deletion_rules()
    {
        var used = _editor.CheckDeleteCommodity(Acme);
        Assert.False(used.CanDelete);
        Assert.Contains(Stock, used.UsedByAccounts);
        Assert.Contains("Assets:Broker:ACME", used.Message);
        Assert.Throws<AccountingException>(() => _editor.DeleteCommodity(Acme));

        var beta = Book.Commodities.Add("NASDAQ", "BETA", "Beta", 100);
        Book.Prices.Add(beta, Usd, D(1, 5), 3);
        var check = _editor.CheckDeleteCommodity(beta);
        Assert.True(check.CanDelete);
        Assert.True(check.NeedsConfirmation);
        Assert.Equal(1, check.PriceCount);
        var e = Assert.Throws<AccountingException>(() => _editor.DeleteCommodity(beta));
        Assert.Equal(ErrorCode.InvalidState, e.Code);
        _editor.DeleteCommodity(beta, deletePrices: true);
        Assert.Null(Book.Commodities.Lookup("NASDAQ", "BETA"));
        Assert.Empty(Book.Prices.All);

        var gamma = Book.Commodities.Add("NASDAQ", "GAMMA", "Gamma", 100);
        Assert.False(_editor.CheckDeleteCommodity(gamma).NeedsConfirmation);
        _editor.DeleteCommodity(gamma);
        Assert.False(_editor.CheckDeleteCommodity(Usd).CanDelete);
    }
}
