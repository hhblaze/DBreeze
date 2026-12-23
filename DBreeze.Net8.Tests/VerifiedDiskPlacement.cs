// Include this file in the .NET 8 application. OpenRegistered, OpenPinned and CaptureWindowsFileSet need the paired DBreeze.Net8 build.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using DBreeze.SchemeInternal;

namespace DBreeze.Deployment;

/// <summary>
/// An independently supplied, ordered placement for one local disk database.
/// Keep it with application deployment settings, outside the mutable runtime configuration.
/// </summary>
internal sealed partial class VerifiedDiskPlacement
{
    private readonly string main;
    private readonly KeyValuePair<string, string>[] rules;

    internal VerifiedDiskPlacement(string absoluteMainFolder,
        IEnumerable<KeyValuePair<string, string>> approvedRules)
    {
        ArgumentNullException.ThrowIfNull(approvedRules);
        main = Folder(absoluteMainFolder, null);
        var snapshot = new List<KeyValuePair<string, string>>();
        var patterns = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in approvedRules)
        {
            ArgumentNullException.ThrowIfNull(pair.Key);
            string effective = DbUserTables.UserTablePatternIsOk(pair.Key);
            if (!patterns.Add(effective))
                throw new ArgumentException("Repeated table pattern: " + effective, nameof(approvedRules));
            snapshot.Add(new(pair.Key, Destination(pair.Value, null)));
        }
        rules = snapshot.ToArray();
    }

    /// <summary>
    /// Verify the complete ordered configuration before creating an engine or starting recovery.
    /// The caller must supply a stable sequence during this call. Each engine gets a private copy.
    /// </summary>
    internal DBreezeEngine Open(string mainFolder,
        IEnumerable<KeyValuePair<string, string>> requestedRules,
        Action<DBreezeConfiguration>? configureOptions = null) =>
        new(CreateConfiguration(mainFolder, requestedRules, configureOptions));

    /// <summary>
    /// Open an existing registered local database only. Requires the matching
    /// DBreeze.Net8 build. Existing local table files are required on
    /// first use. Never fall back to ordinary Open after an error.
    /// </summary>
    internal DBreezeEngine OpenRegistered(string mainFolder,
        IEnumerable<KeyValuePair<string, string>> requestedRules,
        Action<DBreezeConfiguration>? configureOptions = null)
    {
        var config = CreateConfiguration(mainFolder, requestedRules, configureOptions);
        try { return OpenExisting(config, requireRegisteredPlacement: true); }
        catch
        {
            config.Dispose();
            throw;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern DBreezeEngine OpenExisting(DBreezeConfiguration config, bool requireRegisteredPlacement);

    /// <summary>
    /// Capture the registered schema and every local user data file on Windows.
    /// Use a known-good, quiescent database. Store the result outside the database.
    /// A file copy, restore, table rename, creation, deletion or recreation can
    /// require a fresh approval. Ordinary updates leave the file identities intact.
    /// </summary>
    internal static byte[] CaptureWindowsFileSet(DBreezeEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return CaptureFiles(engine);
    }

    /// <summary>
    /// Capture the schema and local user files including .rol and .rhp.
    /// Use the same offline approval process as CaptureWindowsFileSet.
    /// Pass the resulting reference to OpenPinned. Requires the paired build.
    /// This version 2 reference excludes the transaction journal.
    /// </summary>
    internal static byte[] CaptureWindowsFileSetWithRollback(DBreezeEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return CaptureFilesWithRollback(engine);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureWindowsFileSetWithRollback")]
    private static extern byte[] CaptureFilesWithRollback(DBreezeEngine engine);

    /// <summary>
    /// Version 3 also identifies the registered transaction journal and its
    /// rollback files. Capture on a verified, idle database with the paired
    /// build. Older engines can recreate the journal and invalidate this reference.
    /// </summary>
    internal static byte[] CaptureWindowsFileSetWithJournal(DBreezeEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return CaptureFilesWithJournal(engine);
    }

    /// <summary>
    /// Version 4 also checks resources and the deferred indexing queue.
    /// Capture only on a verified, idle database with all system tables open.
    /// </summary>
    internal static byte[] CaptureWindowsFileSetWithSystemTables(DBreezeEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return CaptureSystemTables(engine);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureWindowsFileSetWithSystemTables")]
    private static extern byte[] CaptureSystemTables(DBreezeEngine engine);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureWindowsFileSetWithJournal")]
    private static extern byte[] CaptureFilesWithJournal(DBreezeEngine engine);

    /// <summary>
    /// Require both the registered placement and an independent Windows file set
    /// before opening the transaction journal. Never recapture automatically on error.
    /// </summary>
    internal DBreezeEngine OpenPinned(string mainFolder,
        IEnumerable<KeyValuePair<string, string>> requestedRules, byte[] windowsFileSet,
        Action<DBreezeConfiguration>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(windowsFileSet);
        byte[] expected = (byte[])windowsFileSet.Clone();
        var config = CreateConfiguration(mainFolder, requestedRules, configureOptions);
        try { return OpenFiles(config, expected); }
        catch
        {
            config.Dispose();
            throw;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "CaptureWindowsFileSet")]
    private static extern byte[] CaptureFiles(DBreezeEngine engine);

    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern DBreezeEngine OpenFiles(DBreezeConfiguration config, byte[] windowsFileSet);

    private DBreezeConfiguration CreateConfiguration(string mainFolder,
        IEnumerable<KeyValuePair<string, string>> requestedRules,
        Action<DBreezeConfiguration>? configureOptions)
    {
        ArgumentNullException.ThrowIfNull(requestedRules);
        string cwd = Environment.CurrentDirectory;
        if (!SamePath(main, Folder(mainFolder, cwd)))
            throw new InvalidOperationException("DBreeze main folder differs from the approved placement.");

        int index = 0;
        foreach (var pair in requestedRules)
        {
            if (index >= rules.Length || !String.Equals(pair.Key, rules[index].Key, StringComparison.Ordinal)
                || !SamePath(rules[index].Value, Destination(pair.Value, cwd)))
                throw new InvalidOperationException($"DBreeze placement differs at rule {index + 1}.");
            index++;
        }
        if (index != rules.Length)
            throw new InvalidOperationException($"Missing DBreeze placement rule {index + 1}.");

        var config = new DBreezeConfiguration();
        try
        {
            // Configure search, backup or other options only after the placement check.
            // This instance belongs to the engine. Do not retain or share it.
            configureOptions?.Invoke(config);
            if (config.Storage != DBreezeConfiguration.eStorage.DISK ||
                !String.IsNullOrEmpty(config.DBreezeDataFolderName) ||
                config.AlternativeTablesLocations == null || config.AlternativeTablesLocations.Count != 0)
                throw new InvalidOperationException("Supply DBreeze placement using the Open arguments.");

            config.DBreezeDataFolderName = main;
            var locations = new Dictionary<string, string>(rules.Length, StringComparer.Ordinal);
            foreach (var pair in rules)
                locations.Add(pair.Key, pair.Value);
            config.AlternativeTablesLocations = locations;
        }
        catch
        {
            config.Dispose();
            throw;
        }
        return config;
    }

    private static bool SamePath(string x, string y) => String.Equals(x, y,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Destination(string folder, string? cwd) =>
        folder == String.Empty ? String.Empty : Folder(folder, cwd);

    private static string Folder(string folder, string? cwd)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (cwd == null && !Path.IsPathFullyQualified(folder))
            throw new ArgumentException("An approved folder must be an absolute path.", nameof(folder));
        return Path.TrimEndingDirectorySeparator(cwd == null
            ? Path.GetFullPath(folder) : Path.GetFullPath(folder, cwd));
    }
}
