using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DBreeze.Storage
{
    internal partial class FSR
    {
        private string _journalFile;

        // The open file and its engine's journal kind stay fixed together.
        // Reuse the token for subsequent decisions on this handle.
        internal string JournalFile(string mainFolder) =>
            _journalFile ??= JournalFile(mainFolder, _fileName);

        // A server-side database name is not a base directory on the client.
        internal string ClientJournalFile() => _journalFile ??= ClientJournalFile(_fileName);

        internal static string ClientJournalFile(string path) => PathToken(Path.GetFullPath(path));

        internal static string JournalFile(string mainFolder, string path)
        {
            // Moving a complete directory tree preserves the relative names.
            // A file in the main folder needs only its existing numeric name.
            string relative = Path.GetRelativePath(mainFolder, path);
            if (relative.Length != 0 && relative.AsSpan().IndexOfAnyExceptInRange('0', '9') < 0)
                return relative;

            return PathToken(relative);
        }

        // Include the number and directory without writing deployment paths
        // to the journal. Compare only. Never open a path from the payload.
        private static string PathToken(string path)
        {
            if (OperatingSystem.IsWindows())
                path = path.ToUpperInvariant();
            return "~" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
        }
    }
}
