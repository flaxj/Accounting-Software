using AccountingSoftware.Core;

namespace AccountingSoftware.ImportExport;

/// <summary>
/// Entry point of the ImportExport module: QIF, OFX/QFX and CSV import, the generic import matcher and review
/// model, learned import mappings, and CSV export.
/// </summary>
public static class ImportExportModule
{
    /// <summary>Module name (also the name of the module initializer).</summary>
    public const string Name = "importexport";

    /// <summary>Discriminator of saved CSV presets.</summary>
    public const string CsvPresetDiscriminator = "importexport.csvpreset";

    private static readonly object Gate = new();
    private static bool _registered;

    /// <summary>
    /// Registers the module's persisted entity types and book hooks with the kernel. Idempotent; call once at
    /// start-up (the host and the tests do).
    /// </summary>
    public static void Register()
    {
        lock (Gate)
        {
            if (_registered) return;
            BookSerializer.RegisterModule<CsvImportPreset>(CsvPresetDiscriminator);
            BookSerializer.RegisterModuleInitializer(Name, book =>
            {
                // when accounts are merged, the import data the removed account owned (learned destinations, online
                // id, append choice) moves to the survivor, and mappings that pointed to it follow the survivor
                book.AccountChanged += (_, e) =>
                {
                    if (e.Kind != ChangeKind.Removed || e.MergedInto is null) return;
                    try
                    {
                        AccountImportMap.MergeOwnData(e.Account, e.MergedInto);
                        AccountImportMap.Repoint(book, e.Account.Id, e.MergedInto);
                    }
                    catch (AccountingException) { /* event handlers must not throw; stale entries are ignored on lookup */ }
                };
            });
            _registered = true;
        }
    }
}
