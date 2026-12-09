namespace AccountingSoftware.Core;

/// <summary>
/// A tradable unit: a currency, stock, fund or any other countable thing. Commodities are referenced
/// by their <see cref="UniqueName"/> ("NAMESPACE::MNEMONIC") in persisted data.
/// </summary>
public sealed class Commodity
{
    /// <summary>Namespace of ISO-4217 currencies.</summary>
    public const string CurrencyNamespace = "CURRENCY";
    /// <summary>Deprecated alias that always resolves to <see cref="CurrencyNamespace"/>.</summary>
    public const string Iso4217Alias = "ISO4217";
    /// <summary>Reserved namespace holding the single "template" commodity.</summary>
    public const string TemplateNamespace = "template";
    /// <summary>Namespace that receives commodities wrongly created in the template namespace.</summary>
    public const string UserNamespace = "User";
    /// <summary>Largest allowed <see cref="Fraction"/>.</summary>
    public const int MaxFraction = 1_000_000_000;

    private string _namespace;
    private string _mnemonic;
    private int _fraction;
    private string _fullName = "", _cusip = "", _quoteTimeZone = "";
    private string? _quoteSource, _userSymbol, _defaultSymbol;
    private bool _quoteFlag, _autoQuoteControl = true;

    /// <summary>The table (and through it the book) this commodity is registered in; null while free-standing.</summary>
    internal CommodityTable? Owner;

    /// <summary>Creates a commodity. It only becomes usable in a book once inserted into <see cref="CommodityTable"/>.</summary>
    /// <param name="ns">Namespace, e.g. "CURRENCY", "NASDAQ".</param>
    /// <param name="mnemonic">Ticker / ISO code.</param>
    /// <param name="fullName">Human name.</param>
    /// <param name="fraction">Smallest unit as a denominator (100 = 0.01). Default 10000.</param>
    public Commodity(string ns, string mnemonic, string fullName = "", int fraction = 10000)
    {
        _namespace = NormalizeNamespace(ns, mnemonic);
        _mnemonic = mnemonic ?? "";
        _fullName = fullName ?? "";
        _fraction = CheckFraction(fraction);
        if (IsIso) _quoteSource = "currency";
        Id = DefaultId();
    }

    /// <summary>ISO currencies and the template commodity are never persisted when unmodified, so their id is derived from the unique name.</summary>
    private Guid DefaultId()
    {
        if (!IsIso && _namespace != TemplateNamespace) return Guid.NewGuid();
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("AccountingSoftware.Commodity:" + UniqueName));
        return new Guid(hash.AsSpan(0, 16));
    }

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        Owner?.BeforeCommodityChange();
        var old = field;
        field = value;
        Owner?.AfterCommodityChange(this, property, Convert.ToString(old, System.Globalization.CultureInfo.InvariantCulture), Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
    }

    internal static string NormalizeNamespace(string? ns, string? mnemonic)
    {
        ns = string.IsNullOrEmpty(ns) ? UserNamespace : ns;
        if (ns == Iso4217Alias) return CurrencyNamespace;
        if (ns == TemplateNamespace && mnemonic != "template") return UserNamespace;
        return ns;
    }

    private static int CheckFraction(int f) => f is >= 1 and <= MaxFraction ? f
        : throw new AccountingException(ErrorCode.InvalidArgument, $"Commodity fraction must be between 1 and {MaxFraction}.");

    /// <summary>
    /// Identity. Stable across save/load: persisted for user-defined commodities, derived from the unique name for
    /// ISO currencies. Persisted data should still reference commodities by <see cref="UniqueName"/>.
    /// </summary>
    public Guid Id { get; internal set; }
    /// <summary>Namespace name.</summary>
    public string Namespace => _namespace;
    /// <summary>Ticker / ISO code.</summary>
    public string Mnemonic => _mnemonic;
    // Setters of a commodity registered in a book check that the book is writable, mark it dirty and journal
    // "commodity.changed" with the property and its old / new value.

    /// <summary>Human-readable name.</summary>
    public string FullName { get => _fullName; set => Set(ref _fullName, value ?? ""); }
    /// <summary>Exchange code / ISIN / ISO numeric code.</summary>
    public string Cusip { get => _cusip; set => Set(ref _cusip, value ?? ""); }
    /// <summary>Smallest tradable unit as a denominator (100 = two decimals).</summary>
    public int Fraction { get => _fraction; set => Set(ref _fraction, CheckFraction(value)); }
    /// <summary>User wants online quotes for this commodity.</summary>
    public bool QuoteFlag { get => _quoteFlag; set => Set(ref _quoteFlag, value); }
    /// <summary>Internal name of the quote source ("currency" for ISO currencies).</summary>
    public string? QuoteSource { get => _quoteSource; set => Set(ref _quoteSource, value); }
    /// <summary>Time zone of the quote source.</summary>
    public string QuoteTimeZone { get => _quoteTimeZone; set => Set(ref _quoteTimeZone, value ?? ""); }
    /// <summary>User override of the display symbol.</summary>
    public string? UserSymbol { get => _userSymbol; set => Set(ref _userSymbol, value); }
    /// <summary>Built-in display symbol.</summary>
    public string? DefaultSymbol { get => _defaultSymbol; set => Set(ref _defaultSymbol, value); }
    /// <summary>When true the quote flag of a currency follows its usage automatically.</summary>
    public bool AutoQuoteControl { get => _autoQuoteControl; set => Set(ref _autoQuoteControl, value); }

    /// <summary>Usage-driven quote flag change: no dirty mark, no journal record.</summary>
    internal void SetQuoteFlagSilently(bool flag, bool ensureSource = false) { _quoteFlag = flag; if (ensureSource) _quoteSource ??= "currency"; }
    internal void SetAutoQuoteControlSilently(bool value) => _autoQuoteControl = value;
    /// <summary>Number of accounts denominated in this commodity (not persisted).</summary>
    public int UsageCount { get; internal set; }

    /// <summary>"MNEMONIC (Full name)".</summary>
    public string PrintName => $"{Mnemonic} ({FullName})";
    /// <summary>"NAMESPACE::MNEMONIC" - the persistent reference key.</summary>
    public string UniqueName => $"{Namespace}::{Mnemonic}";
    /// <summary>True for ISO-4217 namespace members.</summary>
    public bool IsIso => _namespace == CurrencyNamespace;
    /// <summary>True when the commodity is a currency (may be a transaction currency).</summary>
    public bool IsCurrency => _namespace is CurrencyNamespace or "GNC_LEGACY_CURRENCIES";
    /// <summary>Symbol for display: user symbol, else default symbol, else the mnemonic.</summary>
    public string Symbol => !string.IsNullOrEmpty(UserSymbol) ? UserSymbol! : !string.IsNullOrEmpty(DefaultSymbol) ? DefaultSymbol! : Mnemonic;

    /// <summary>Same namespace and mnemonic (fraction and name are ignored).</summary>
    public bool Equiv(Commodity? other) => other is not null && other._namespace == _namespace && other._mnemonic == _mnemonic;

    /// <summary>Rounds a value half-up to this commodity's fraction.</summary>
    public Rational Round(Rational value, RoundingMode mode = RoundingMode.HalfUp) => value.ConvertTo(Fraction, mode);

    internal void Rename(string ns, string mnemonic)
    {
        _namespace = NormalizeNamespace(ns, mnemonic);
        _mnemonic = mnemonic;
        if (IsIso) { _quoteSource = "currency"; Id = DefaultId(); }
    }

    internal void CopyDataFrom(Commodity o)
    {
        _fullName = o._fullName; _cusip = o._cusip; _fraction = o._fraction; _quoteFlag = o._quoteFlag; _quoteSource = o._quoteSource;
        _quoteTimeZone = o._quoteTimeZone; _userSymbol = o._userSymbol; _defaultSymbol = o._defaultSymbol; _autoQuoteControl = o._autoQuoteControl;
    }

    /// <inheritdoc/>
    public override string ToString() => UniqueName;
}

/// <summary>The per-book registry of commodities, pre-seeded with ISO-4217 currencies and the "template" commodity.</summary>
public sealed class CommodityTable
{
    private static readonly Dictionary<string, string> RenamedIso = new()
    {
        ["RUR"] = "RUB", ["PLZ"] = "PLN", ["UAG"] = "UAH", ["NIS"] = "ILS", ["MXP"] = "MXN", ["TRL"] = "TRY",
    };

    private readonly Dictionary<string, Dictionary<string, Commodity>> _namespaces = new(StringComparer.Ordinal);
    private readonly List<string> _namespaceOrder = new();
    private readonly Book? _book;

    internal CommodityTable(Book? book)
    {
        _book = book;
        AddInternal(new Commodity(Commodity.TemplateNamespace, "template", "template", 1));
        foreach (var c in IsoCurrencies.Create()) AddInternal(c);
    }

    private static (string ns, string mn) Normalize(string ns, string mnemonic)
    {
        ns = Commodity.NormalizeNamespace(ns, mnemonic);
        if (ns == Commodity.CurrencyNamespace && RenamedIso.TryGetValue(mnemonic, out var renamed)) mnemonic = renamed;
        return (ns, mnemonic);
    }

    internal void BeforeCommodityChange() => _book?.EnsureWritable();

    internal void AfterCommodityChange(Commodity c, string property, string? oldValue, string? newValue)
    {
        if (_book is null || _book.IsLoading) return;
        _book.MarkDirty();
        _book.Journal.RecordKernelEvent("commodity.changed", c.UniqueName, c.Id, property, oldValue, newValue);
    }

    /// <summary>True when <paramref name="commodity"/> is the very instance registered in this table.</summary>
    public bool IsRegistered(Commodity? commodity) =>
        commodity is not null && _namespaces.TryGetValue(commodity.Namespace, out var map) && map.TryGetValue(commodity.Mnemonic, out var c) && ReferenceEquals(c, commodity);

    private void AddInternal(Commodity c)
    {
        c.Owner = this;
        if (!_namespaces.TryGetValue(c.Namespace, out var map))
        {
            map = new Dictionary<string, Commodity>(StringComparer.Ordinal);
            _namespaces[c.Namespace] = map;
            _namespaceOrder.Add(c.Namespace);
        }
        map[c.Mnemonic] = c;
    }

    /// <summary>Finds a commodity by namespace and mnemonic ("ISO4217" and renamed ISO codes are translated).</summary>
    public Commodity? Lookup(string ns, string mnemonic)
    {
        (ns, mnemonic) = Normalize(ns, mnemonic);
        return _namespaces.TryGetValue(ns, out var map) && map.TryGetValue(mnemonic, out var c) ? c : null;
    }

    /// <summary>Finds a commodity by "NAMESPACE::MNEMONIC".</summary>
    public Commodity? LookupUnique(string uniqueName)
    {
        int i = uniqueName.IndexOf("::", StringComparison.Ordinal);
        return i < 0 ? null : Lookup(uniqueName[..i], uniqueName[(i + 2)..]);
    }

    /// <summary>Finds an ISO currency by code, e.g. "USD".</summary>
    /// <exception cref="AccountingException">Unknown code.</exception>
    public Commodity Currency(string isoCode) => Lookup(Commodity.CurrencyNamespace, isoCode)
        ?? throw new AccountingException(ErrorCode.NotFound, $"Unknown currency '{isoCode}'.");

    /// <summary>Finds a commodity by its print name within a namespace.</summary>
    public Commodity? FindByPrintName(string ns, string printName) =>
        GetCommodities(ns).FirstOrDefault(c => c.PrintName == printName);

    /// <summary>
    /// Inserts a commodity. If one with the same namespace and mnemonic already exists, the existing object is
    /// overwritten with the new data and returned (callers must use the returned instance).
    /// </summary>
    public Commodity Insert(Commodity commodity)
    {
        ArgumentNullException.ThrowIfNull(commodity);
        _book?.EnsureWritable();
        var (ns, mn) = Normalize(commodity.Namespace, commodity.Mnemonic);
        if (ns != commodity.Namespace || mn != commodity.Mnemonic) commodity.Rename(ns, mn);
        var existing = Lookup(ns, mn);
        if (existing is not null)
        {
            if (!ReferenceEquals(existing, commodity))
            {
                existing.CopyDataFrom(commodity);
                if (_book is { IsLoading: false }) _book.Journal.RecordKernelEvent("commodity.changed", existing.UniqueName, existing.Id, "*", null, null);
            }
            _book?.MarkDirty();
            return existing;
        }
        if (commodity.Owner is not null && !ReferenceEquals(commodity.Owner, this))
            throw new AccountingException(ErrorCode.InvalidArgument, $"Commodity {commodity.UniqueName} already belongs to another book; create a new instance.");
        AddInternal(commodity);
        _book?.MarkDirty();
        if (_book is { IsLoading: false }) _book.Journal.RecordKernelEvent("commodity.added", commodity.UniqueName, commodity.Id);
        return commodity;
    }

    /// <summary>Convenience: creates and inserts a commodity.</summary>
    public Commodity Add(string ns, string mnemonic, string fullName = "", int fraction = 10000) =>
        Insert(new Commodity(ns, mnemonic, fullName, fraction));

    /// <summary>
    /// Removes a commodity if this exact object is registered (false otherwise). A commodity that is still
    /// referenced - by an account, as a transaction currency, by a price, or as the book's default currency - cannot be
    /// removed, because the saved file could not be loaded again.
    /// </summary>
    /// <exception cref="AccountingException"><see cref="ErrorCode.InvalidState"/> when the commodity is in use.</exception>
    public bool Remove(Commodity commodity)
    {
        ArgumentNullException.ThrowIfNull(commodity);
        _book?.EnsureWritable();
        if (!IsRegistered(commodity)) return false;
        if (_book is not null && _book.DescribeCommodityUse(commodity) is { } use)
            throw new AccountingException(ErrorCode.InvalidState, $"Commodity {commodity.UniqueName} cannot be removed: it is used by {use}.");
        _namespaces[commodity.Namespace].Remove(commodity.Mnemonic);
        commodity.Owner = null;
        _book?.MarkDirty();
        if (_book is { IsLoading: false }) _book.Journal.RecordKernelEvent("commodity.removed", commodity.UniqueName, commodity.Id);
        return true;
    }

    /// <summary>Namespace names in creation order.</summary>
    public IReadOnlyList<string> Namespaces => _namespaceOrder;

    /// <summary>Commodities of one namespace, ordered by mnemonic.</summary>
    public IReadOnlyList<Commodity> GetCommodities(string ns)
    {
        ns = Commodity.NormalizeNamespace(ns, "template");
        return _namespaces.TryGetValue(ns, out var map) ? map.Values.OrderBy(c => c.Mnemonic, StringComparer.Ordinal).ToList() : Array.Empty<Commodity>();
    }

    /// <summary>Every commodity in the table.</summary>
    public IEnumerable<Commodity> All => _namespaceOrder.SelectMany(n => _namespaces[n].Values);

    /// <summary>All commodities except currencies and the template commodity.</summary>
    public IEnumerable<Commodity> NonCurrency => All.Where(c => c.Namespace is not (Commodity.CurrencyNamespace or Commodity.TemplateNamespace));

    /// <summary>Commodities flagged for online quotes that have a quote source.</summary>
    public IReadOnlyList<Commodity> GetQuotable() => All.Where(c => c.QuoteFlag && !string.IsNullOrEmpty(c.QuoteSource)).ToList();

    /// <summary>Called when an account starts using a commodity; auto-enables quotes for ISO currencies.</summary>
    public void IncrementUsage(Commodity c)
    {
        if (c.UsageCount == 0 && !c.QuoteFlag && c.AutoQuoteControl && c.IsIso) c.SetQuoteFlagSilently(true, ensureSource: true);
        c.UsageCount++;
    }

    /// <summary>Called when an account stops using a commodity; auto-disables quotes for unused ISO currencies.</summary>
    public void DecrementUsage(Commodity c)
    {
        if (c.UsageCount == 0) return;
        c.UsageCount--;
        if (c.UsageCount == 0 && c.QuoteFlag && c.AutoQuoteControl && c.IsIso) c.SetQuoteFlagSilently(false);
    }

    /// <summary>User toggles the quote flag; for ISO currencies auto-control stays on only if the choice equals the automatic one.</summary>
    public void UserSetQuoteFlag(Commodity c, bool flag)
    {
        _book?.EnsureWritable();
        c.QuoteFlag = flag;
        if (c.IsIso) c.AutoQuoteControl = (!flag && c.UsageCount == 0) || (flag && c.UsageCount != 0);
        _book?.MarkDirty();
    }
}

internal static class IsoCurrencies
{
    // code|name|numeric|fraction|symbol
    private const string Data = @"
AED|UAE Dirham|784|100|
AFN|Afghani|971|100|
ALL|Lek|008|100|
AMD|Armenian Dram|051|100|
ANG|Netherlands Antillean Guilder|532|100|
AOA|Kwanza|973|100|
ARS|Argentine Peso|032|100|$
AUD|Australian Dollar|036|100|$
AWG|Aruban Florin|533|100|
AZN|Azerbaijan Manat|944|100|
BAM|Convertible Mark|977|100|
BBD|Barbados Dollar|052|100|$
BDT|Taka|050|100|
BGN|Bulgarian Lev|975|100|
BHD|Bahraini Dinar|048|1000|
BIF|Burundi Franc|108|1|
BMD|Bermudian Dollar|060|100|$
BND|Brunei Dollar|096|100|$
BOB|Boliviano|068|100|
BRL|Brazilian Real|986|100|R$
BSD|Bahamian Dollar|044|100|$
BTN|Ngultrum|064|100|
BWP|Pula|072|100|
BYN|Belarusian Ruble|933|100|
BZD|Belize Dollar|084|100|$
CAD|Canadian Dollar|124|100|$
CDF|Congolese Franc|976|100|
CHF|Swiss Franc|756|100|CHF
CLP|Chilean Peso|152|1|$
CNY|Yuan Renminbi|156|100|¥
COP|Colombian Peso|170|100|$
CRC|Costa Rican Colon|188|100|
CUP|Cuban Peso|192|100|
CVE|Cabo Verde Escudo|132|100|
CZK|Czech Koruna|203|100|Kč
DJF|Djibouti Franc|262|1|
DKK|Danish Krone|208|100|kr
DOP|Dominican Peso|214|100|$
DZD|Algerian Dinar|012|100|
EGP|Egyptian Pound|818|100|
ERN|Nakfa|232|100|
ETB|Ethiopian Birr|230|100|
EUR|Euro|978|100|€
FJD|Fiji Dollar|242|100|$
FKP|Falkland Islands Pound|238|100|£
GBP|Pound Sterling|826|100|£
GEL|Lari|981|100|
GHS|Ghana Cedi|936|100|
GIP|Gibraltar Pound|292|100|£
GMD|Dalasi|270|100|
GNF|Guinean Franc|324|1|
GTQ|Quetzal|320|100|
GYD|Guyana Dollar|328|100|$
HKD|Hong Kong Dollar|344|100|$
HNL|Lempira|340|100|
HTG|Gourde|332|100|
HUF|Forint|348|100|Ft
IDR|Rupiah|360|100|Rp
ILS|New Israeli Sheqel|376|100|₪
INR|Indian Rupee|356|100|₹
IQD|Iraqi Dinar|368|1000|
IRR|Iranian Rial|364|100|
ISK|Iceland Krona|352|1|kr
JMD|Jamaican Dollar|388|100|$
JOD|Jordanian Dinar|400|1000|
JPY|Yen|392|1|¥
KES|Kenyan Shilling|404|100|
KGS|Som|417|100|
KHR|Riel|116|100|
KMF|Comorian Franc|174|1|
KPW|North Korean Won|408|100|
KRW|Won|410|1|₩
KWD|Kuwaiti Dinar|414|1000|
KYD|Cayman Islands Dollar|136|100|$
KZT|Tenge|398|100|
LAK|Lao Kip|418|100|
LBP|Lebanese Pound|422|100|
LKR|Sri Lanka Rupee|144|100|
LRD|Liberian Dollar|430|100|$
LSL|Loti|426|100|
LYD|Libyan Dinar|434|1000|
MAD|Moroccan Dirham|504|100|
MDL|Moldovan Leu|498|100|
MGA|Malagasy Ariary|969|5|
MKD|Denar|807|100|
MMK|Kyat|104|100|
MNT|Tugrik|496|100|
MOP|Pataca|446|100|
MRU|Ouguiya|929|5|
MUR|Mauritius Rupee|480|100|
MVR|Rufiyaa|462|100|
MWK|Malawi Kwacha|454|100|
MXN|Mexican Peso|484|100|$
MYR|Malaysian Ringgit|458|100|RM
MZN|Mozambique Metical|943|100|
NAD|Namibia Dollar|516|100|$
NGN|Naira|566|100|₦
NIO|Cordoba Oro|558|100|
NOK|Norwegian Krone|578|100|kr
NPR|Nepalese Rupee|524|100|
NZD|New Zealand Dollar|554|100|$
OMR|Rial Omani|512|1000|
PAB|Balboa|590|100|
PEN|Sol|604|100|
PGK|Kina|598|100|
PHP|Philippine Peso|608|100|₱
PKR|Pakistan Rupee|586|100|
PLN|Zloty|985|100|zł
PYG|Guarani|600|1|
QAR|Qatari Rial|634|100|
RON|Romanian Leu|946|100|
RSD|Serbian Dinar|941|100|
RUB|Russian Ruble|643|100|₽
RWF|Rwanda Franc|646|1|
SAR|Saudi Riyal|682|100|
SBD|Solomon Islands Dollar|090|100|$
SCR|Seychelles Rupee|690|100|
SDG|Sudanese Pound|938|100|
SEK|Swedish Krona|752|100|kr
SGD|Singapore Dollar|702|100|$
SHP|Saint Helena Pound|654|100|£
SLE|Leone|925|100|
SOS|Somali Shilling|706|100|
SRD|Surinam Dollar|968|100|$
SSP|South Sudanese Pound|728|100|
STN|Dobra|930|100|
SYP|Syrian Pound|760|100|
SZL|Lilangeni|748|100|
THB|Baht|764|100|฿
TJS|Somoni|972|100|
TMT|Turkmenistan New Manat|934|100|
TND|Tunisian Dinar|788|1000|
TOP|Pa'anga|776|100|
TRY|Turkish Lira|949|100|₺
TTD|Trinidad and Tobago Dollar|780|100|$
TWD|New Taiwan Dollar|901|100|$
TZS|Tanzanian Shilling|834|100|
UAH|Hryvnia|980|100|₴
UGX|Uganda Shilling|800|1|
USD|US Dollar|840|100|$
UYU|Peso Uruguayo|858|100|$
UZS|Uzbekistan Sum|860|100|
VES|Bolivar Soberano|928|100|
VND|Dong|704|1|₫
VUV|Vatu|548|1|
WST|Tala|882|100|
XAF|CFA Franc BEAC|950|1|
XAG|Silver (troy ounce)|961|1000000|
XAU|Gold (troy ounce)|959|1000000|
XCD|East Caribbean Dollar|951|100|$
XDR|Special Drawing Rights|960|1000000|
XOF|CFA Franc BCEAO|952|1|
XPD|Palladium (troy ounce)|964|1000000|
XPF|CFP Franc|953|1|
XPT|Platinum (troy ounce)|962|1000000|
XXX|No currency|999|1000000|
YER|Yemeni Rial|886|100|
ZAR|Rand|710|100|R
ZMW|Zambian Kwacha|967|100|
ZWL|Zimbabwe Dollar|932|100|$
ATS|Austrian Schilling|040|100|
BEF|Belgian Franc|056|100|
CYP|Cyprus Pound|196|100|
DEM|Deutsche Mark|276|100|DM
EEK|Estonian Kroon|233|100|
ESP|Spanish Peseta|724|100|
FIM|Finnish Markka|246|100|
FRF|French Franc|250|100|
GRD|Greek Drachma|300|100|
HRK|Croatian Kuna|191|100|
IEP|Irish Pound|372|100|
ITL|Italian Lira|380|1|
LTL|Lithuanian Litas|440|100|
LUF|Luxembourg Franc|442|100|
LVL|Latvian Lats|428|100|
MTL|Maltese Lira|470|100|
NLG|Netherlands Guilder|528|100|
PTE|Portuguese Escudo|620|100|
SIT|Slovenian Tolar|705|100|
SKK|Slovak Koruna|703|100|
";

    internal static readonly Dictionary<string, (string Name, string Numeric, int Fraction, string Symbol)> Seed = Parse();

    private static Dictionary<string, (string, string, int, string)> Parse()
    {
        var d = new Dictionary<string, (string, string, int, string)>(StringComparer.Ordinal);
        foreach (var line in Data.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = line.Split('|');
            d[p[0]] = (p[1], p[2], int.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture), p.Length > 4 ? p[4] : "");
        }
        return d;
    }

    internal static IEnumerable<Commodity> Create()
    {
        foreach (var (code, v) in Seed)
            yield return new Commodity(Commodity.CurrencyNamespace, code, v.Name, v.Fraction) { Cusip = v.Numeric, DefaultSymbol = v.Symbol.Length == 0 ? null : v.Symbol };
    }

    /// <summary>True when the commodity is a built-in currency with no user customisation (need not be persisted).</summary>
    internal static bool IsPristine(Commodity c) =>
        c.IsIso && Seed.TryGetValue(c.Mnemonic, out var v) && c.FullName == v.Name && c.Cusip == v.Numeric && c.Fraction == v.Fraction
        && (c.DefaultSymbol ?? "") == v.Symbol && string.IsNullOrEmpty(c.UserSymbol) && c.AutoQuoteControl && string.IsNullOrEmpty(c.QuoteTimeZone)
        && c.QuoteSource == "currency"
        && c.QuoteFlag == (c.UsageCount > 0);     // under auto-control the flag follows usage; anything else is a user choice
}
