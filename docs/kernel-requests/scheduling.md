# Kernel requests: Scheduling

No blocking requests. The module is built entirely on the documented extension points (entity collections,
slots, account events, the clock and `Rational`).

Optional, low priority:

```
## scheduling: create a transaction without the balancing scrub
Need:        a way to commit one transaction with the auto-balance scrub off (per transaction, not book-wide)
Why:         GnuCash posts an unbalanced scheduled-transaction template as it is; here the kernel adds an
             Imbalance-<CUR> split on commit
Workaround:  accepted as is (the editor validation warns about unbalanced templates before they are saved)
```

## Status (integration)
Open by design: every committed transaction balances. See `docs/KERNEL-REQUESTS.md`.
