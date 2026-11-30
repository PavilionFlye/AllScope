using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AllScope
{
    /// <summary>
    /// Installs a published release over the running copy, no installer needed. Windows won't let a running .exe be
    /// overwritten, but it does let it be renamed: each file AllScope replaces is renamed to "name.old-allscope", the new
    /// one goes in its place, and AllScope restarts into it. The next start deletes the renamed files. If anything goes
    /// wrong partway, the old files are put back.
    ///
    /// The zip only comes from this repository's GitHub releases over HTTPS, and it's only used if its SHA-256 matches the
    /// checksum GitHub lists for that file and the AllScope.exe inside is the version the release says.
    /// </summary>
    internal static class SelfUpdate
    {
        public const string OldSuffix = ".old-allscope";
        static string ExeInZip = "AllScope.exe";

        public static string TempFolder { get { return Path.Combine(Path.GetTempPath(), "AllScope-update"); } }

        /// <summary>Is this the download link of a release file from AllScope's own repository? Pure, for tests.</summary>
        public static bool IsOurAsset(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out u)) return false;
            return u.Scheme == Uri.UriSchemeHttps && string.Equals(u.Host, "github.com", StringComparison.OrdinalIgnoreCase)
                && u.AbsolutePath.StartsWith("/" + UpdateCheck.Repo + "/releases/download/", StringComparison.OrdinalIgnoreCase)
                && u.AbsolutePath.IndexOf("..", StringComparison.Ordinal) < 0;
        }

        /// <summary>Can this release be installed automatically (a zip from our repo with a checksum)?</summary>
        public static bool CanInstall(UpdateCheck.Release r)
        {
            return r != null && r.Version != null && IsOurAsset(r.ZipUrl) && r.Sha256 != null && Regex.IsMatch(r.Sha256, "^[0-9a-f]{64}$");
        }

        /// <summary>Downloads the release zip into <paramref name="folder"/> and checks its size and SHA-256. Returns its path.</summary>
        public static string Download(UpdateCheck.Release r, string folder, Action<long, long> progress, Func<bool> cancelled)
        {
            if (!CanInstall(r)) throw new InvalidOperationException("This release can't be installed automatically.");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "AllScope-" + r.Version.ToString(3) + ".zip");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(r.ZipUrl);
            req.UserAgent = "AllScope/" + UpdateCheck.Current;
            req.Timeout = 30000; req.ReadWriteTimeout = 30000;
            req.AllowAutoRedirect = true;   // GitHub hands the file over from its download servers
            long total = 0;
            using (var sha = SHA256.Create())
            {
                using (var resp = req.GetResponse())
                using (var src = resp.GetResponseStream())
                using (var dst = File.Create(path))
                {
                    var buf = new byte[64 * 1024];
                    int n;
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (cancelled != null && cancelled()) throw new OperationCanceledException();
                        dst.Write(buf, 0, n);
                        sha.TransformBlock(buf, 0, n, null, 0);
                        total += n;
                        if (r.ZipSize > 0 && total > r.ZipSize) throw new InvalidDataException("The download is bigger than GitHub says the file is, so it wasn't used.");
                        if (progress != null) progress(total, r.ZipSize);
                    }
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                if (r.ZipSize > 0 && total != r.ZipSize) throw new InvalidDataException("The download stopped early (" + total + " of " + r.ZipSize + " bytes). Try again.");
                string hex = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                if (hex != r.Sha256) throw new InvalidDataException("The download doesn't match the checksum GitHub lists for it, so it wasn't used.");
            }
            return path;
        }

        /// <summary>
        /// Unpacks the "AllScope" folder of the zip into <paramref name="folder"/>\new and returns that folder. Anything outside
        /// that folder in the zip, or any path that tries to climb out of it, is refused.
        /// </summary>
        public static string Extract(string zipPath, string folder)
        {
            string root = Path.GetFullPath(Path.Combine(folder, "new"));
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.CreateDirectory(root);
            string rootSep = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (var fs = File.OpenRead(zipPath))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    string name = e.FullName.Replace('\\', '/');
                    if (!name.StartsWith("AllScope/", StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = name.Substring("AllScope/".Length);
                    if (rel.Length == 0 || rel.EndsWith("/")) continue;   // a folder
                    if (rel.StartsWith("/") || rel.Contains(":") || rel.Split('/').Any(p => p == ".." || p == "." || p.Length == 0))
                        throw new InvalidDataException("The update contains an unexpected path (" + e.FullName + "), so it wasn't used.");
                    string dest = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(rootSep, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The update contains an unexpected path (" + e.FullName + "), so it wasn't used.");
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using (var s = e.Open())
                    using (var d = File.Create(dest)) s.CopyTo(d);
                }
            }
            if (!File.Exists(Path.Combine(root, ExeInZip))) throw new InvalidDataException("The update doesn't contain AllScope.exe, so it wasn't used.");
            return root;
        }

        /// <summary>Checks that the unpacked AllScope.exe really is AllScope at the expected version.</summary>
        public static void CheckExe(string newRoot, Version expected)
        {
            AssemblyName an;
            try { an = AssemblyName.GetAssemblyName(Path.Combine(newRoot, ExeInZip)); }
            catch (Exception ex) { throw new InvalidDataException("The AllScope.exe in the update couldn't be read (" + ex.Message + "), so it wasn't used."); }
            if (!string.Equals(an.Name, "AllScope", StringComparison.Ordinal))
                throw new InvalidDataException("The update's AllScope.exe isn't AllScope (" + an.Name + "), so it wasn't used.");
            if (expected != null && (an.Version == null || UpdateCheck.IsNewer(an.Version, expected) || UpdateCheck.IsNewer(expected, an.Version)))
                throw new InvalidDataException("The update's AllScope.exe is version " + an.Version + ", not " + expected.ToString(3) + " as the release says, so it wasn't used.");
        }

        /// <summary>
        /// Puts the unpacked files into <paramref name="appDir"/>. AllScope.exe goes in as <paramref name="exeName"/> (whatever
        /// the running copy is called). Existing files are renamed to "name.old-allscope" first. Returns how many files were
        /// written. On any failure, everything is put back as it was and the error is passed on.
        /// </summary>
        public static int Install(string newRoot, string appDir, string exeName)
        {
            var moved = new List<KeyValuePair<string, string>>();   // file -> its renamed original
            var written = new List<string>();
            try
            {
                foreach (var src in Directory.GetFiles(newRoot, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string rel = src.Substring(newRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (string.Equals(rel, ExeInZip, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(exeName)) rel = exeName;
                    string dst = Path.Combine(appDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    if (File.Exists(dst))
                    {
                        string bak = dst + OldSuffix;
                        if (File.Exists(bak))
                        {
                            try { File.SetAttributes(bak, FileAttributes.Normal); File.Delete(bak); }
                            catch { bak = dst + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + OldSuffix; }   // still in use from an earlier update
                        }
                        File.Move(dst, bak);   // works on the running .exe too
                        moved.Add(new KeyValuePair<string, string>(dst, bak));
                    }
                    File.Copy(src, dst);
                    written.Add(dst);
                }
                return written.Count;
            }
            catch
            {
                Rollback(moved, written);
                throw;
            }
        }

        static void Rollback(List<KeyValuePair<string, string>> moved, List<string> written)
        {
            foreach (var w in written) { try { File.SetAttributes(w, FileAttributes.Normal); File.Delete(w); } catch (Exception ex) { Log.Write("Update rollback, delete " + w + ": " + ex.Message); } }
            for (int i = moved.Count - 1; i >= 0; i--)
            {
                try { if (File.Exists(moved[i].Key)) File.Delete(moved[i].Key); File.Move(moved[i].Value, moved[i].Key); }
                catch (Exception ex) { Log.Write("Update rollback, restore " + moved[i].Key + ": " + ex.Message); }
            }
        }

        /// <summary>Deletes the files an earlier update renamed (they can't go while the old copy is still closing). Returns how many are left.</summary>
        public static int CleanupOld(string appDir)
        {
            int left = 0;
            foreach (var dir in new[] { appDir, Path.Combine(appDir, "Fixes") })
            {
                string[] files;
                try { if (!Directory.Exists(dir)) continue; files = Directory.GetFiles(dir, "*" + OldSuffix); } catch { continue; }
                foreach (var f in files)
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                    catch { left++; }
                }
            }
            return left;
        }

        /// <summary>Removes the downloaded zip and unpacked files.</summary>
        public static void DeleteTemp()
        {
            try { if (Directory.Exists(TempFolder)) Directory.Delete(TempFolder, true); } catch { }
        }

        /// <summary>The first paragraph of a release's notes, as plain text (for "what's new" in a dialog). Pure, for tests.</summary>
        public static string Summary(string notes, int max = 420)
        {
            if (string.IsNullOrWhiteSpace(notes)) return null;
            var para = new List<string>();
            foreach (var raw in notes.Replace("\r\n", "\n").Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0) { if (para.Count > 0) break; continue; }
                if (l.StartsWith("#") || l.StartsWith("---")) { if (para.Count > 0) break; continue; }
                para.Add(l);
            }
            if (para.Count == 0) return null;
            string s = Regex.Replace(string.Join(" ", para), @"\*\*|`|__", "");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > max) { int cut = s.LastIndexOf(' ', max); s = s.Substring(0, cut > max / 2 ? cut : max).TrimEnd(',', ';', ' ') + "…"; }
            return s;
        }
    }
}
