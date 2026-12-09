# Kernel requests: Audit

No requests. The module is built on the documented extension points: one module entity (`AuditEngagement`,
discriminator `audit.engagement`), `Book.Execute` / `CurrentUser` for attribution, journal events for the audit-trail
mirror, `BalanceQuery`, the read-only transaction, split and journal data, the clock and `Rational`. The kernel
(`AccountingSoftware.Core`) and the other modules were not changed.
