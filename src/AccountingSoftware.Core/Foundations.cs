namespace AccountingSoftware.Core;

/// <summary>Machine-readable reason attached to every <see cref="AccountingException"/>.</summary>
public enum ErrorCode
{
    /// <summary>Unspecified domain rule violation.</summary>
    General,
    /// <summary>An argument was invalid (null, empty, out of range).</summary>
    InvalidArgument,
    /// <summary>Arithmetic: division by zero.</summary>
    DivideByZero,
    /// <summary>Arithmetic: operands were required to share a denominator and did not.</summary>
    DenominatorMismatch,
    /// <summary>Arithmetic: rounding mode Never was requested but a remainder exists.</summary>
    Remainder,
    /// <summary>Arithmetic: a value does not fit the requested representation.</summary>
    Overflow,
    /// <summary>The book, transaction or entity is read-only.</summary>
    ReadOnly,
    /// <summary>A transaction or split was mutated without an open edit.</summary>
    NotEditing,
    /// <summary>Account type / hierarchy rule violation.</summary>
    IncompatibleAccountType,
    /// <summary>An entity was not found.</summary>
    NotFound,
    /// <summary>An entity with the same identity already exists.</summary>
    Duplicate,
    /// <summary>The operation is not valid in the current state (e.g. void an already voided transaction).</summary>
    InvalidState,
    /// <summary>The data file is locked by another session.</summary>
    Locked,
    /// <summary>The data file was written by a newer version or uses unknown features.</summary>
    TooNew,
    /// <summary>The data file is corrupt or cannot be parsed.</summary>
    DataCorrupt,
    /// <summary>File-system level failure while saving/loading/backing up.</summary>
    Io,
    /// <summary>A module vetoed the operation (e.g. an account still referenced by an invoice).</summary>
    Vetoed,
    /// <summary>No price is available for a required conversion.</summary>
    NoPrice,
}

/// <summary>The single exception type thrown by the kernel for domain-rule violations.</summary>
public class AccountingException : Exception
{
    /// <summary>Machine-readable reason.</summary>
    public ErrorCode Code { get; }

    /// <summary>Creates a domain exception.</summary>
    public AccountingException(ErrorCode code, string message, Exception? inner = null) : base(message, inner) => Code = code;
}

/// <summary>Injectable time source. All kernel timestamps come from the book's clock so tests are deterministic.</summary>
public interface IClock
{
    /// <summary>The current instant.</summary>
    DateTimeOffset Now { get; }
    /// <summary>The zone used to derive "today" and calendar-day boundaries.</summary>
    TimeZoneInfo TimeZone { get; }
}

/// <summary>Extension helpers for <see cref="IClock"/>.</summary>
public static class ClockExtensions
{
    /// <summary>Today's calendar date in the clock's zone.</summary>
    public static DateOnly Today(this IClock clock) => clock.ToLocalDate(clock.Now);

    /// <summary>The calendar date of an instant in the clock's zone.</summary>
    public static DateOnly ToLocalDate(this IClock clock, DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, clock.TimeZone).DateTime);

    /// <summary>The last representable instant (23:59:59) of a calendar day in the clock's zone.</summary>
    public static DateTimeOffset EndOfDay(this IClock clock, DateOnly date)
    {
        var local = date.ToDateTime(new TimeOnly(23, 59, 59));
        return new DateTimeOffset(local, clock.TimeZone.GetUtcOffset(local));
    }

    /// <summary>The first instant (00:00:00) of a calendar day in the clock's zone.</summary>
    public static DateTimeOffset StartOfDay(this IClock clock, DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, clock.TimeZone.GetUtcOffset(local));
    }
}

/// <summary>Wall-clock implementation of <see cref="IClock"/>.</summary>
public sealed class SystemClock : IClock
{
    /// <summary>Shared instance.</summary>
    public static SystemClock Instance { get; } = new();
    /// <inheritdoc/>
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
    /// <inheritdoc/>
    public TimeZoneInfo TimeZone => TimeZoneInfo.Local;
}

/// <summary>A settable clock for tests and replay. Time only moves when told to.</summary>
public sealed class ManualClock : IClock
{
    /// <summary>Creates a clock frozen at <paramref name="now"/> (UTC zone unless given).</summary>
    public ManualClock(DateTimeOffset now, TimeZoneInfo? zone = null) { Now = now; TimeZone = zone ?? TimeZoneInfo.Utc; }
    /// <summary>Creates a clock frozen at noon UTC of the given date.</summary>
    public ManualClock(int year, int month, int day) : this(new DateTimeOffset(year, month, day, 12, 0, 0, TimeSpan.Zero)) { }
    /// <inheritdoc/>
    public DateTimeOffset Now { get; set; }
    /// <inheritdoc/>
    public TimeZoneInfo TimeZone { get; set; }
    /// <summary>Moves the clock forward.</summary>
    public void Advance(TimeSpan by) => Now += by;
}
