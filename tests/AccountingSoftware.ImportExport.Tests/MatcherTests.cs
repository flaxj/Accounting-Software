using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport.Tests;

public class MatcherTests
{
    private static readonly DateOnly D1 = new(2026, 6, 1);

    [Fact]
    public void A_row_without_candidates_defaults_to_add_and_posts_a_balanced_transaction()
    {
        var t = new TestBook();
        var session = new ImportSession(t.Book);
        var rows = session.AddDrafts(new[] { t.Draft(t.Bank, "-45.10", D1, "SUPERMARKET 123", onlineId: "F1", memo: "card") });

        var row = Assert.Single(rows);
        Assert.Equal(ImportAction.Add, row.Action);
        Assert.Empty(row.Matches);
        Assert.True(row.NeedsDestination);
        Assert.Null(row.DestAccount);

        session.SetDestination(row, t.Food);
        var result = session.Apply();

        Assert.Equal(1, result.Added);
        var txn = Assert.Single(result.CreatedTransactions);
        Assert.Equal(2, txn.Splits.Count);
        Assert.True(txn.IsBalanced);
        Assert.Equal(TestBook.R("-45.10"), t.Bank.Balance);
        Assert.Equal(TestBook.R("45.10"), t.Food.Balance);
        var first = txn.FindSplit(t.Bank)!;
        Assert.Equal(ReconcileState.Cleared, first.ReconcileState);
        Assert.Equal("F1", first.OnlineId);
        Assert.Equal("card", first.Memo);
        Assert.Equal(ImportRowStatus.Added, row.Status);
        Assert.Same(txn, row.ResultTransaction);
    }

    [Fact]
    public void Added_transactions_carry_original_entry_attribution_and_the_source_slot()
    {
        var t = new TestBook();
        var session = new ImportSession(t.Book);
        var draft = t.Draft(t.Bank, "-10", D1, "Coffee");
        draft.OriginalEnteredAt = new DateTimeOffset(2026, 6, 1, 8, 30, 0, TimeSpan.Zero);
        draft.OriginalEnteredBy = "ofx:BANK1";
        var second = t.Draft(t.Bank, "-11", D1, "Tea");
        session.AddDrafts(new[] { draft, second });
        ImportResult result;
        using (t.Book.ActAs("bob")) result = session.Apply();

        var a = result.CreatedTransactions[0];
        Assert.Equal(draft.OriginalEnteredAt, a.OriginalEnteredAt);
        Assert.Equal("ofx:BANK1", a.OriginalEnteredBy);
        Assert.Equal("bob", a.EnteredBy);
        Assert.Equal(t.Clock.Now, a.EnteredAt);
        Assert.Equal("test", a.Slots.GetString("import.source"));

        var b = result.CreatedTransactions[1];
        Assert.Equal("import:test", b.OriginalEnteredBy);
        Assert.Equal(D1, DateOnly.FromDateTime(b.OriginalEnteredAt!.Value.UtcDateTime));
    }

    [Fact]
    public void Original_entry_stamping_can_be_switched_off()
    {
        var t = new TestBook();
        var session = new ImportSession(t.Book, ImportSettings.Default with { StampOriginalEntry = false });
        session.AddDrafts(new[] { t.Draft(t.Bank, "-10", D1, "Coffee") });
        var txn = session.Apply().CreatedTransactions[0];
        Assert.Null(txn.OriginalEnteredAt);
        Assert.Null(txn.OriginalEnteredBy);
    }

    [Fact]
    public void An_unbalanced_row_without_destination_is_balanced_by_the_kernel()
    {
        var t = new TestBook();
        var session = new ImportSession(t.Book);
        session.AddDrafts(new[] { t.Draft(t.Bank, "-5", D1, "Mystery") });
        var txn = session.Apply().CreatedTransactions[0];
        Assert.True(txn.IsBalanced);
        Assert.Equal(TestBook.R("5"), t.Book.FindAccountByFullName("Imbalance-USD")!.Balance);
    }

    [Fact]
    public void A_draft_whose_online_id_exists_in_the_account_is_dropped_silently()
    {
        var t = new TestBook();
        var s1 = new ImportSession(t.Book);
        s1.AddDrafts(new[] { t.Draft(t.Bank, "-20", D1, "Shop", onlineId: "X-1") });
        s1.Apply();

        var s2 = new ImportSession(t.Book);
        var again = t.Draft(t.Bank, "-20", D1, "Shop", onlineId: "X-1");
        Assert.True(s2.ExistsOnlineId(again));
        var rows = s2.AddDrafts(new[] { again, t.Draft(t.Bank, "-7", D1, "New", onlineId: "X-2"), t.Draft(t.Bank, "-7", D1, "New", onlineId: "X-2") });
        Assert.Single(rows);
        Assert.Equal(2, s2.DuplicatesDropped);   // one from the book, one repeated inside the batch
        Assert.Equal("X-2", rows[0].FirstSplit.OnlineId);
    }

    [Fact]
    public void The_same_online_id_in_another_account_is_not_a_duplicate()
    {
        var t = new TestBook();
        var s1 = new ImportSession(t.Book);
        s1.AddDrafts(new[] { t.Draft(t.Bank, "-20", D1, "Shop", onlineId: "X-1") });
        s1.Apply();
        var s2 = new ImportSession(t.Book);
        Assert.Single(s2.AddDrafts(new[] { t.Draft(t.Savings, "-20", D1, "Shop", onlineId: "X-1") }));
    }

    [Fact]
    public void An_exact_amount_and_date_match_defaults_to_clear_and_attaches_the_online_id()
    {
        var t = new TestBook();
        var existing = t.Book.Post(D1, "Groceries", (t.Food, 45), (t.Bank, -45));
        var session = new ImportSession(t.Book);
        var row = session.AddDrafts(new[] { t.Draft(t.Bank, "-45", D1, "ZZZ", onlineId: "F9") })[0];

        var match = Assert.Single(row.Matches);
        Assert.Equal(6, match.Probability);
        Assert.False(match.UpdateProposed);
        Assert.Equal(ImportAction.Clear, row.Action);
        Assert.Equal(PendingMatchType.Auto, session.GetPendingMatch(existing.FindSplit(t.Bank)!));

        var result = session.Apply();
        Assert.Equal(1, result.Cleared);
        Assert.Empty(result.CreatedTransactions);
        var split = existing.FindSplit(t.Bank)!;
        Assert.Equal(ReconcileState.Cleared, split.ReconcileState);
        Assert.Equal("F9", split.OnlineId);
        Assert.Single(t.Book.Transactions);
        Assert.Equal("Groceries", existing.Description);
    }

    [Fact]
    public void Clear_does_not_downgrade_a_reconciled_split()
    {
        var t = new TestBook();
        var existing = t.Book.Post(D1, "Groceries", (t.Food, 45), (t.Bank, -45));
        existing.FindSplit(t.Bank)!.SetReconcileState(ReconcileState.Reconciled, D1);
        var session = new ImportSession(t.Book);
        session.AddDrafts(new[] { t.Draft(t.Bank, "-45", D1, "Groceries", onlineId: "F9") });
        session.Apply();
        Assert.Equal(ReconcileState.Reconciled, existing.FindSplit(t.Bank)!.ReconcileState);
    }

    [Fact]
    public void Scores_follow_the_heuristic_table()
    {
        var t = new TestBook();
        var txn = t.Book.NewTransaction(null, D1, "ACME Hardware Store");
        txn.Num = "0101";
        txn.AddSplit(t.Food, 100, "x");
        txn.AddSplit(t.Bank, -100, "invoice 7");
        txn.Commit();
        var candidate = txn.FindSplit(t.Bank)!;
        var session = new ImportSession(t.Book, ImportSettings.Default with { DisplayThreshold = -100 });

        int Score(string amount, DateOnly date, string desc, string num = "", string memo = "") =>
            session.Score(t.Draft(t.Bank, amount, date, desc, num: num, memo: memo), candidate)!.Probability;

        Assert.Equal(6, Score("-100", D1, ""));                                   // amount +3, date +3
        Assert.Equal(5, Score("-101.50", D1, ""));                                // fuzzy amount +2
        Assert.Equal(-2, Score("-150", D1, ""));                                  // amount -5
        Assert.Equal(5, Score("-100", D1.AddDays(4), ""));                        // date within threshold +2
        Assert.Equal(3, Score("-100", D1.AddDays(10), ""));                       // between thresholds 0
        Assert.Equal(-2, Score("-100", D1.AddDays(15), ""));                      // beyond: -5
        Assert.Equal(10, Score("-100", D1, "", num: "101"));                      // numeric equal +4
        Assert.Equal(4, Score("-100", D1, "", num: "102"));                       // different -2
        Assert.Equal(8, Score("-100", D1, "", memo: "INVOICE 7"));                // memo equal +2
        Assert.Equal(7, Score("-100", D1, "", memo: "invoice 8"));                // memo first half +1
        Assert.Equal(8, Score("-100", D1, "acme hardware store"));                // description equal +2
        Assert.Equal(7, Score("-100", D1, "ACME Hardware Shop #2"));              // description first half +1
        Assert.Equal(6, Score("-100", D1, "Other"));

        Assert.True(session.Score(t.Draft(t.Bank, "-101", D1, ""), candidate)!.UpdateProposed);
        Assert.Null(new ImportSession(t.Book).Score(t.Draft(t.Bank, "-150", D1.AddDays(20), ""), candidate));
    }

    [Fact]
    public void The_number_heuristic_uses_the_split_action_when_the_book_says_so()
    {
        var t = new TestBook();
        t.Book.UseSplitActionForNum = true;
        var txn = t.Book.NewTransaction(null, D1, "x");
        txn.AddSplit(t.Food, 100, 100, "", "");
        txn.AddSplit(t.Bank, -100, -100, "", "77");
        txn.Commit();
        var session = new ImportSession(t.Book);
        var draft = t.Draft(t.Bank, "-100", D1, "");
        draft.FirstSplit!.Action = "77";
        Assert.Equal(10, session.Score(draft, txn.FindSplit(t.Bank)!)!.Probability);
    }

    [Fact]
    public void A_yellow_zone_match_defaults_to_skip_or_to_update_when_skip_is_disabled()
    {
        var t = new TestBook();
        t.Book.Post(D1, "Groceries", (t.Food, 45), (t.Bank, -45));
        var draft = t.Draft(t.Bank, "-46", D1, "zzz");      // 2 + 3 = 5: between add (3) and clear (6)

        var row = new ImportSession(t.Book).AddDrafts(new[] { draft })[0];
        Assert.Equal(5, row.SelectedMatch!.Probability);
        Assert.Equal(ImportAction.Skip, row.Action);

        row = new ImportSession(t.Book, ImportSettings.Default with { SkipEnabled = false }).AddDrafts(new[] { draft })[0];
        Assert.Equal(ImportAction.Update, row.Action);

        row = new ImportSession(t.Book, ImportSettings.Default with { SkipEnabled = false, UpdateEnabled = false }).AddDrafts(new[] { draft })[0];
        Assert.Equal(ImportAction.Add, row.Action);
    }

    [Fact]
    public void A_low_score_defaults_to_add_but_keeps_the_candidate_listed()
    {
        var t = new TestBook();
        t.Book.Post(D1, "Groceries", (t.Food, 45), (t.Bank, -45));
        var row = new ImportSession(t.Book).AddDrafts(new[] { t.Draft(t.Bank, "-45", D1.AddDays(9), "zzz") })[0];   // 3 + 0
        Assert.Equal(3, row.Matches[0].Probability);
        Assert.Equal(ImportAction.Add, row.Action);
    }

    [Fact]
    public void Update_rewrites_date_amount_counter_split_and_text_then_clears()
    {
        var t = new TestBook();
        var existing = t.Book.Post(D1, "Fuel station", (t.Fuel, 60), (t.Bank, -60));
        var session = new ImportSession(t.Book);
        var draft = t.Draft(t.Bank, "-61.25", D1.AddDays(1), "Fuel station", onlineId: "U1", memo: "pump 4");
        draft.Notes = "imported note";
        var row = session.AddDrafts(new[] { draft })[0];

        Assert.Equal(6, row.SelectedMatch!.Probability);          // 2 + 2 + 2
        Assert.True(row.SelectedMatch.UpdateProposed);
        Assert.Equal(ImportAction.Update, row.Action);

        var result = session.Apply();
        Assert.Equal(1, result.Updated);
        Assert.Equal(D1.AddDays(1), existing.PostedDate);
        Assert.Equal(TestBook.R("-61.25"), existing.FindSplit(t.Bank)!.Value);
        Assert.Equal(TestBook.R("61.25"), existing.FindSplit(t.Fuel)!.Value);
        Assert.Equal(2, existing.Splits.Count);
        Assert.Equal("pump 4", existing.FindSplit(t.Bank)!.Memo);
        Assert.Equal("imported note", existing.Notes);
        Assert.Equal(ReconcileState.Cleared, existing.FindSplit(t.Bank)!.ReconcileState);
        Assert.Equal("U1", existing.FindSplit(t.Bank)!.OnlineId);
        Assert.Equal(ImportRowStatus.Updated, row.Status);
    }

    [Fact]
    public void Update_with_append_text_appends_unless_already_contained_and_remembers_the_choice()
    {
        var t = new TestBook();
        var existing = t.Book.Post(D1, "Fuel", (t.Fuel, 60), (t.Bank, -60));
        existing.Edit(x => x.Notes = "my own note");
        var session = new ImportSession(t.Book);
        var draft = t.Draft(t.Bank, "-60", D1, "FUEL STATION 44");
        draft.Notes = "own";
        var row = session.AddDrafts(new[] { draft })[0];
        row.AppendText = true;
        session.SetAction(row, ImportAction.Update);
        session.Apply();

        Assert.Equal("Fuel|FUEL STATION 44", existing.Description);
        Assert.Equal("my own note", existing.Notes);              // "own" is already contained
        Assert.True(AccountImportMap.GetAppendText(t.Bank));
        Assert.True(new ImportSession(t.Book).AddDrafts(new[] { t.Draft(t.Bank, "-1", D1, "x") })[0].AppendText);
    }

    [Fact]
    public void Update_leaves_a_cleared_counter_split_alone_and_warns()
    {
        var t = new TestBook();
        var existing = t.Book.Post(D1, "Transfer", (t.Savings, 60), (t.Bank, -60));
        existing.FindSplit(t.Savings)!.SetReconcileState(ReconcileState.Cleared);
        var session = new ImportSession(t.Book);
        var row = session.AddDrafts(new[] { t.Draft(t.Bank, "-61", D1, "Transfer") })[0];
        session.SetAction(row, ImportAction.Update);
        var result = session.Apply();

        Assert.Equal(TestBook.R("60"), existing.FindSplit(t.Savings)!.Value);
        Assert.Equal(TestBook.R("-61"), existing.FindSplit(t.Bank)!.Value);
        Assert.True(existing.IsBalanced);                         // kernel added an imbalance split
        Assert.Equal(3, existing.Splits.Count);
        Assert.Contains(result.Warnings, w => w.Contains("already cleared"));
    }

    [Fact]
    public void Updating_a_read_only_transaction_fails_that_row_only()
    {
        var t = new TestBook();
        var locked = t.Book.Post(D1, "Locked", (t.Food, 10), (t.Bank, -10));
        locked.SetReadOnly("period closed");
        var session = new ImportSession(t.Book);
        var rows = session.AddDrafts(new[] { t.Draft(t.Bank, "-11", D1, "Locked"), t.Draft(t.Bank, "-99", D1, "Other") });
        session.SetAction(rows[0], ImportAction.Update);
        var result = session.Apply();

        Assert.Equal(ImportRowStatus.Failed, rows[0].Status);
        Assert.NotNull(rows[0].Error);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Added);
        Assert.Equal(TestBook.R("-10"), locked.FindSplit(t.Bank)!.Value);
    }

    [Fact]
    public void Two_rows_never_keep_the_same_existing_split_as_top_match()
    {
        var t = new TestBook();
        var existing = t.Book.Post(D1, "Coffee", (t.Food, 4), (t.Bank, -4));
        var session = new ImportSession(t.Book);
        var rows = session.AddDrafts(new[]
        {
            t.Draft(t.Bank, "-4", D1, "zzz"),          // 6
            t.Draft(t.Bank, "-4", D1, "Coffee"),       // 8: wins
            t.Draft(t.Bank, "-4", D1, "yyy"),          // 6
        });

        Assert.Equal(ImportAction.Add, rows[0].Action);
        Assert.Null(rows[0].SelectedMatch);
        Assert.Equal(ImportAction.Clear, rows[1].Action);
        Assert.Same(existing.FindSplit(t.Bank), rows[1].SelectedMatch!.Split);
        Assert.Equal(ImportAction.Add, rows[2].Action);
    }

    [Fact]
    public void A_tie_between_rows_favours_the_earlier_row()
    {
        var t = new TestBook();
        t.Book.Post(D1, "Coffee", (t.Food, 4), (t.Bank, -4));
        var rows = new ImportSession(t.Book).AddDrafts(new[] { t.Draft(t.Bank, "-4", D1, "a"), t.Draft(t.Bank, "-4", D1, "b") });
        Assert.Equal(ImportAction.Clear, rows[0].Action);
        Assert.Equal(ImportAction.Add, rows[1].Action);
    }

    [Fact]
    public void Splits_that_already_carry_an_online_id_or_lie_outside_the_window_are_not_candidates()
    {
        var t = new TestBook();
        var matched = t.Book.Post(D1, "Coffee", (t.Food, 4), (t.Bank, -4));
        matched.FindSplit(t.Bank)!.SetOnlineId("OLD");
        t.Book.Post(D1.AddDays(-60), "Coffee", (t.Food, 4), (t.Bank, -4));
        var session = new ImportSession(t.Book, ImportSettings.Default with { DisplayThreshold = -100 });
        var row = session.AddDrafts(new[] { t.Draft(t.Bank, "-4", D1, "Coffee", onlineId: "NEW") })[0];
        Assert.Empty(row.Matches);
        Assert.Equal(ImportAction.Add, row.Action);
    }

    [Fact]
    public void The_user_can_pick_any_split_of_the_account_as_match_and_change_actions()
    {
        var t = new TestBook();
        var far = t.Book.Post(D1.AddDays(-30), "Old one", (t.Food, 80), (t.Bank, -80));
        var session = new ImportSession(t.Book);
        var row = session.AddDrafts(new[] { t.Draft(t.Bank, "-4", D1, "Coffee", onlineId: "N1") })[0];
        Assert.Throws<AccountingException>(() => session.SetAction(row, ImportAction.Clear));
        Assert.Throws<AccountingException>(() => session.SelectMatch(row, far.FindSplit(t.Food)));

        session.SelectMatch(row, far.FindSplit(t.Bank));
        Assert.True(row.MatchSelectedManually);
        Assert.Equal(ImportAction.Clear, row.Action);
        Assert.Equal(ImportAction.Add, row.PreviousAction);
        Assert.Equal(PendingMatchType.Manual, session.GetPendingMatch(far.FindSplit(t.Bank)!));

        session.SelectMatch(row, null);
        Assert.Equal(ImportAction.Add, row.Action);
        Assert.Equal(PendingMatchType.None, session.GetPendingMatch(far.FindSplit(t.Bank)!));

        session.SetAction(row, ImportAction.Skip);
        var result = session.Apply();
        Assert.Equal(1, result.Skipped);
        Assert.Single(t.Book.Transactions);
        Assert.Throws<AccountingException>(() => session.Apply());
        Assert.Throws<AccountingException>(() => session.SetAction(row, ImportAction.Add));
    }

    [Fact]
    public void A_foreign_currency_destination_uses_the_explicit_amount_or_the_price_hint_or_assumes_rate_one()
    {
        var t = new TestBook();
        var eur = t.Book.Commodities.Currency("EUR");
        var eurAccount = t.Book.CreateAccount("Euro cash", AccountType.Cash, eur, t.Assets);

        var session = new ImportSession(t.Book);
        var hinted = t.Draft(t.Bank, "-110", D1, "Exchange A");
        hinted.LastSplit = new LastSplitInfo { Account = eurAccount, Price = TestBook.R("1.10"), Memo = "fx" };
        var rows = session.AddDrafts(new[] { hinted, t.Draft(t.Bank, "-220", D1, "Exchange B"), t.Draft(t.Bank, "-50", D1, "Exchange C") });
        Assert.Same(eurAccount, rows[0].DestAccount);
        Assert.True(rows[0].DestSelectedManually);
        Assert.Equal(TestBook.R("100"), rows[0].ComputeDestAmount());
        session.SetDestination(rows[1], eurAccount, TestBook.R("190"));
        session.SetDestination(rows[2], eurAccount);
        Assert.Null(rows[2].ComputeDestAmount());
        var result = session.Apply();

        var a = result.CreatedTransactions[0].FindSplit(eurAccount)!;
        Assert.Equal(TestBook.R("100"), a.Amount);
        Assert.Equal(TestBook.R("110"), a.Value);
        Assert.Equal("fx", a.Memo);
        Assert.Equal(TestBook.R("190"), result.CreatedTransactions[1].FindSplit(eurAccount)!.Amount);
        Assert.Equal(TestBook.R("50"), result.CreatedTransactions[2].FindSplit(eurAccount)!.Amount);
        Assert.Contains(result.Warnings, w => w.Contains("rate of 1"));
        // a price was recorded from the imported split
        var price = t.Book.Prices.GetPrices(eur, t.Book.DefaultCurrency).First();
        Assert.Equal(PriceSource.SplitImport, price.Source);
    }

    [Fact]
    public void A_draft_with_a_void_reason_is_voided_after_it_is_added()
    {
        var t = new TestBook();
        var session = new ImportSession(t.Book);
        var draft = t.Draft(t.Bank, "-10", D1, "Cancelled");
        draft.AddSplit(t.Food, 10, 10);
        draft.VoidReason = "bounced";
        session.AddDrafts(new[] { draft });
        var txn = session.Apply().CreatedTransactions[0];
        Assert.True(txn.IsVoided);
        Assert.Equal("bounced", txn.VoidReason);
        Assert.True(t.Bank.Balance.IsZero);
    }

    [Fact]
    public void Drafts_without_a_source_account_are_dropped()
    {
        var t = new TestBook();
        var session = new ImportSession(t.Book);
        var empty = new ImportDraft { PostedDate = D1, Currency = t.Book.DefaultCurrency };
        Assert.Empty(session.AddDrafts(new[] { empty }));
        Assert.Equal(1, session.InvalidDropped);
    }
}
