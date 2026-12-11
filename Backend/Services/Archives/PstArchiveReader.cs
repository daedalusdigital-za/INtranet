using XstReader;
using P = XstReader.ElementProperties.PropertyCanonicalName;

namespace ProjectTracker.API.Services.Archives
{
    /// <summary>
    /// Shared PST helpers for the Email Archive browser (ArchivesController) and Overseer's owner scan.
    /// </summary>
    public static class PstArchiveReader
    {
        /// <summary>
        /// Open a PST. Deliberately NOT disposed: XstReader 1.0.6's Dispose starts a background thread
        /// (XstElement.ClearContents) that re-reads the file after it is closed and throws "magic cookie is
        /// missing" on that thread, which kills the whole backend process (seen 2 Dec 2026, reproduced
        /// locally). Dropping the reference lets GC release the memory and close the file handle instead.
        /// </summary>
        public static XstFile Open(string path) => new XstFile(path);

        public static IEnumerable<XstFolder> AllFolders(IEnumerable<XstFolder> folders)
        {
            foreach (var f in folders)
            {
                yield return f;
                if (f.HasSubFolders)
                    foreach (var c in AllFolders(f.Folders)) yield return c;
            }
        }

        private static readonly P[] SenderAddressTags =
        {
            P.PidTagSenderSmtpAddress, P.PidTagSenderEmailAddress,
            P.PidTagSentRepresentingSmtpAddress, P.PidTagSentRepresentingEmailAddress,
        };

        private static readonly P[] ReceivedByAddressTags =
        {
            P.PidTagReceivedBySmtpAddress, P.PidTagReceivedByEmailAddress,
            P.PidTagReceivedRepresentingSmtpAddress, P.PidTagReceivedRepresentingEmailAddress,
        };

        /// <summary>The sender's SMTP address when the PST has one (Exchange senders may only carry an X500 DN).</summary>
        public static string SenderAddress(XstMessage m) => FirstAddress(m, SenderAddressTags);

        /// <summary>The mailbox that received the message: the archive owner's address for mail in Inbox-like folders.</summary>
        public static string ReceivedByAddress(XstMessage m) => FirstAddress(m, ReceivedByAddressTags);

        public static string ReceivedByName(XstMessage m)
        {
            var n = Str(m, P.PidTagReceivedByName);
            return n.Length > 0 ? n : Str(m, P.PidTagReceivedRepresentingName);
        }

        public static string SenderName(XstMessage m)
        {
            var n = Str(m, P.PidTagSentRepresentingName);
            if (n.Length == 0) n = Str(m, P.PidTagSenderName);
            if (n.Length == 0) { try { n = m.From ?? ""; } catch { } }
            return n.Trim();
        }

        public static string Str(XstMessage m, P tag)
        {
            try { return (m.PropertyValue(tag) as string)?.Trim() ?? ""; } catch { return ""; }
        }

        private static string FirstAddress(XstMessage m, P[] tags)
        {
            foreach (var tag in tags)
            {
                var v = Str(m, tag);
                if (v.Contains('@')) return v;
            }
            return "";
        }

        /// <summary>Recursively list real .pst files, excluding temp/backup artefacts.</summary>
        public static IEnumerable<string> EnumeratePstFiles(string root)
        {
            return Directory.EnumerateFiles(root, "*.pst", SearchOption.AllDirectories)
                .Where(f =>
                {
                    var name = Path.GetFileName(f);
                    return !name.StartsWith("~") &&
                           !name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) &&
                           !name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) &&
                           !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
                });
        }
    }
}
