using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DBreeze
{
    // Shared source with the optional offline registration helper. Never read a
    // path from the record. Only compare the caller's ordered, resolved rules.
    internal static class DiskPlacementRecord
    {
        internal static byte[] Key => "@@@@DiskPlacement"u8.ToArray();

        internal static byte[] Encode(string home, IEnumerable<KeyValuePair<string, string>> rules, string cwd)
        {
            string Folder(string path)
            {
                string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, cwd));
                return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
            }

            // BinaryWriter prefixes each UTF-8 string by its byte count, including
            // the empty destination of a memory rule. Pattern names are case-sensitive.
            using var bytes = new MemoryStream();
            using (var writer = new BinaryWriter(bytes, new UTF8Encoding(false, true), leaveOpen: true))
            {
                writer.Write(Folder(home));
                foreach (var rule in rules)
                {
                    writer.Write(rule.Key);
                    writer.Write(rule.Value == String.Empty ? String.Empty : Folder(rule.Value));
                }
            }
            byte[] record = new byte[33];
            record[0] = 1;
            SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)), record.AsSpan(1));
            return record;
        }
    }
}
