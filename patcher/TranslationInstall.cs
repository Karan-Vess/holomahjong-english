using System;
using System.Diagnostics;
using System.Linq;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

internal sealed class PackageManifest
{
    public string GameVersion { get; set; }
    public string CatalogBuild { get; set; }
    public string CatalogHash { get; set; }
    public string CatalogSha256 { get; set; }
    public string Release { get; set; }
    public PackageFile[] Files { get; set; }

    // Preserve the embedded JSON. Reflection-based serialization can change
    // property order across processes even for the same package.
    internal string ResourceJson { get; private set; }

    internal static PackageManifest Read(string resource = "PackageManifest")
    {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
        {
            if (stream == null)
                return null;
            using (var reader = new StreamReader(stream))
            {
                string json = reader.ReadToEnd();
                var package = new JavaScriptSerializer().Deserialize<PackageManifest>(json);
                package.ResourceJson = json;
                return package;
            }
        }
    }
}

internal sealed class PackageFile
{
    public string Path { get; set; }
    public string Mode { get; set; }
    public string Payload { get; set; }
    public string StockHash { get; set; }
    public string TargetHash { get; set; }
    public string CachePath { get; set; }
    public string CacheHash { get; set; }
}

internal sealed class TranslationInstall
{
    internal const string Player = "HoloMahjong.exe";
    private const string Marker = ".holomahjong-english";
    private const string ActiveManifest = ".active-manifest.json";
    private const string English = "English";
    private const string Stage = ".english-stage";
    private const string Backup = ".english-backup";
    private const string CatalogFolder = "Aiming Inc_/HoloMahjong/com.unity.addressables";
    private const string DownloadHelp =
        " Open the Japanese game with the official launcher on this Windows account. " +
        "Finish downloading, reach Home, then close the game and retry.";

    private readonly PackageManifest package;
    private readonly string payloadDirectory;
    private readonly string cacheDirectory;

    internal static string DefaultCacheDirectory()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(local),
            "LocalLow", "Unity", "Aiming Inc__HoloMahjong");
    }

    internal TranslationInstall(PackageManifest package, string payloadDirectory, string cacheDirectory = null)
    {
        this.package = package;
        this.payloadDirectory = payloadDirectory;
        this.cacheDirectory = cacheDirectory ?? DefaultCacheDirectory();
    }

    internal string Install(string selectedFolder, Action<string> progress)
    {
        string gameFolder = System.IO.Path.GetFullPath(selectedFolder);
        string translation = PathIn(gameFolder, "Translation");
        if (!String.Equals(translation, System.IO.Path.GetDirectoryName(payloadDirectory), StringComparison.OrdinalIgnoreCase) ||
            !Directory.Exists(payloadDirectory))
            throw new InvalidOperationException("Extract the entire Translation folder beside the original HoloMahjong.exe, then run setup from that folder.");

        var root = System.IO.Path.GetPathRoot(gameFolder);
        if (!String.Equals(new DriveInfo(root).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The selected game must be on an NTFS drive to use hard links.");

        string target = PathIn(translation, English);
        string stage = PathIn(translation, Stage);
        string backup = PathIn(translation, Backup);
        foreach (var file in package.Files)
        {
            string installedPath = System.IO.Path.Combine(backup, file.Path.Replace('/', '\\'));
            if (installedPath.Length >= 260 || System.IO.Path.GetDirectoryName(installedPath).Length >= 248)
                throw new InvalidOperationException("The selected game folder is nested too deeply for Windows. Move or reinstall the game in a shorter folder path and try again.");
        }

        progress("Checking the game version...");
        VerifyStock(gameFolder);
        foreach (var file in package.Files)
        {
            if (file.Payload != null && !File.Exists(PathIn(payloadDirectory, file.Payload)))
                throw new InvalidOperationException("The translation package is incomplete. Extract the complete Translation folder.");
        }

        using (var gate = new InstallGate(gameFolder))
        {
            var games = Process.GetProcessesByName("HoloMahjong");
            foreach (var game in games)
                game.Dispose();
            if (games.Length != 0)
                throw new InvalidOperationException("Close HoloMahjong before updating the English translation.");

            progress("Checking Japanese game data...");
            VerifyDownloads();
            DeleteManaged(stage);
            if (Directory.Exists(backup))
            {
                RequireManaged(backup);
                if (Directory.Exists(target))
                {
                    RequireManaged(target);
                    DeleteManaged(backup);
                }
                else
                    Directory.Move(backup, target);
            }

            string legacy = KnownLegacy(gameFolder, translation);
            string previous = Directory.Exists(target) ? target : legacy;
            if (previous == target)
                RequireManaged(target);

            bool keep = previous == target && HasCurrentManifest(target) && InstalledMatches(gameFolder, target);
            string shortcut;
            if (keep)
                shortcut = CreateShortcut(translation, gameFolder, legacy);
            else
            {
                try
                {
                    Directory.CreateDirectory(stage);
                    File.WriteAllText(PathIn(stage, Marker), package.Release);
                    progress("Setting up the translated game files...");
                    foreach (var file in package.Files)
                        Materialize(file, gameFolder, stage, previous);

                    CheckInstalled(gameFolder, stage);
                    if (previous != null)
                    {
                        string saved = PathIn(previous, "saved");
                        if (File.Exists(saved))
                            throw new IOException("Expected a directory at " + saved);
                        if (Directory.Exists(saved))
                            CopySavedDirectory(saved, PathIn(stage, "saved"));
                    }
                    // Downloads may have changed while the deltas were being applied.
                    VerifyDownloads();
                    File.WriteAllText(PathIn(stage, ActiveManifest), package.ResourceJson);
                    if (Directory.Exists(target))
                        Directory.Move(target, backup);
                    try
                    {
                        Directory.Move(stage, target);
                        shortcut = CreateShortcut(translation, gameFolder, legacy);
                    }
                    catch
                    {
                        DeleteManaged(target);
                        if (Directory.Exists(backup))
                            Directory.Move(backup, target);
                        throw;
                    }
                    DeleteManaged(backup);
                }
                finally
                {
                    DeleteManaged(stage);
                }
            }

            // The first release did not have an ownership marker. Only remove
            // that legacy folder after verifying every expected game file.
            if (legacy != null)
                DeleteLegacy(legacy);
            return shortcut;
        }
    }

    internal void Play(string selectedFolder)
    {
        string gameFolder = System.IO.Path.GetFullPath(selectedFolder);
        string translation = PathIn(gameFolder, "Translation");
        using (var gate = new InstallGate(gameFolder))
        {
            VerifyDownloads();
            string target = PathIn(translation, English);
            if (!Directory.Exists(target) || !HasCurrentManifest(target))
                throw new InvalidOperationException(
                    "The installed translation does not match this launcher. Run English Setup to install or repair this patch first.");
            // Only the embedded manifest can authorize the files that will be launched.
            VerifyStock(gameFolder);
            CheckInstalled(gameFolder, target);
            VerifyDownloads();
            using (Process.Start(new ProcessStartInfo
            {
                FileName = PathIn(target, Player), WorkingDirectory = target, UseShellExecute = false,
            })) { }
        }
    }

    private bool HasCurrentManifest(string target)
    {
        string marker = PathIn(target, Marker);
        string manifest = PathIn(target, ActiveManifest);
        if (!File.Exists(marker) || !File.Exists(manifest) ||
            new FileInfo(marker).Length != package.Release.Length || File.ReadAllText(marker) != package.Release)
            return false;
        string expected = package.ResourceJson;
        return new FileInfo(manifest).Length == Encoding.UTF8.GetByteCount(expected) &&
            File.ReadAllText(manifest) == expected;
    }

    private static bool IsHex(string value, int length)
    {
        return value != null && value.Length == length && value.All(Uri.IsHexDigit);
    }

    // The pinned English catalog cannot discover a data-only update. Check the
    // Japanese catalog in the same Windows profile as the Unity bundle cache.
    private void VerifyDownloads()
    {
        if (!IsHex(package.CatalogBuild, 32) || !IsHex(package.CatalogHash, 32) ||
            !IsHex(package.CatalogSha256, 64))
            throw new InvalidOperationException("This English package has no valid data version. Download a complete, current patch.");

        var unity = new DirectoryInfo(cacheDirectory).Parent;
        if (unity == null || unity.Parent == null)
            throw new InvalidOperationException("Setup could not verify the required Japanese game data." + DownloadHelp);
        string folder = PathIn(unity.Parent.FullName, CatalogFolder);
        string catalog = PathIn(folder, "catalog_0.0.0.json");
        string tokenFile = PathIn(folder, "catalog_0.0.0.hash");
        if (!File.Exists(catalog) || !File.Exists(tokenFile) || new FileInfo(tokenFile).Length != 32)
            throw new InvalidOperationException(
                "Setup could not verify the required Japanese game data. The downloaded catalog is missing or incomplete." + DownloadHelp);
        string token = File.ReadAllText(tokenFile);
        if (!IsHex(token, 32))
            throw new InvalidOperationException("The downloaded Japanese catalog checksum is damaged." + DownloadHelp);

        // The build ID is for display. Only the exact downloaded JSON and its
        // companion token can match, even if a partial file has the right ID.
        if (!String.Equals(token, package.CatalogHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "The downloaded Japanese game data differs from this patch, even if the game version is unchanged. " +
                "This patch requires catalog " + package.CatalogBuild.Substring(0, 8) + " for HoloMahjong " +
                package.GameVersion + "." + DownloadHelp +
                " If this persists, use the Japanese shortcut and check for a compatible English patch.");
        if (!HashMatches(catalog, package.CatalogSha256))
            throw new InvalidOperationException("The Japanese catalog is incomplete or differs from this English patch." + DownloadHelp);

        foreach (var file in package.Files)
        {
            if (file.Mode != "cache-delta")
                continue;
            string source = PathIn(cacheDirectory, file.CachePath);
            if (!CachedBundleDelta.HasCompleteHeader(source))
                throw new InvalidOperationException(
                    "Setup could not verify the required Japanese game data. A bundle is missing or incomplete (" +
                    file.Payload + ")." + DownloadHelp);
        }
    }

    private void VerifyStock(string gameFolder)
    {
        if (!File.Exists(PathIn(gameFolder, Player)) || !Directory.Exists(PathIn(gameFolder, "HoloMahjong_Data")))
            throw new InvalidOperationException("Choose the original game folder containing HoloMahjong.exe and HoloMahjong_Data.");
        foreach (var file in package.Files)
        {
            if (file.StockHash != null)
                VerifyFile(PathIn(gameFolder, file.Path), file.StockHash,
                    "This patch supports HoloMahjong " + package.GameVersion +
                    " and the installed build no longer matches. Check Releases for a compatible patch. " +
                    "You can still use the regular game shortcut.");
        }
    }

    private bool InstalledMatches(string gameFolder, string path)
    {
        try
        {
            CheckInstalled(gameFolder, path);
            return true;
        }
        catch (InvalidOperationException) { return false; }
        catch (IOException) { return false; }
    }

    private string KnownLegacy(string gameFolder, string translation)
    {
        string path = PathIn(translation, "English-453fc56a50c2");
        if (!Directory.Exists(path))
            return null;
        var legacy = package.Release == "453fc56a50c2" ? package : PackageManifest.Read("LegacyPackageManifest");
        if (legacy == null || legacy.Release != "453fc56a50c2")
            return null;
        var oldInstall = new TranslationInstall(legacy, payloadDirectory);
        return oldInstall.InstalledMatches(gameFolder, path) ? path : null;
    }

    private static void RequireManaged(string path)
    {
        string marker = PathIn(path, Marker);
        if (!File.Exists(marker))
            throw new InvalidOperationException("Setup could not verify ownership of " + path + ". Move that folder aside before continuing.");
        string release = File.ReadAllText(marker);
        if (release.Length != 12 || release.Any(ch => !Uri.IsHexDigit(ch)))
            throw new InvalidOperationException("The translation installation marker is invalid: " + path);
    }

    // The client keeps local chat history and logs under English/saved.
    // Copy before the swap so a failed update leaves the original intact.
    private static void CopySavedDirectory(string source, string destination)
    {
        RejectReparsePoint(source);
        RejectReparsePoint(destination);
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source))
        {
            RejectReparsePoint(file);
            File.Copy(file, PathIn(destination, System.IO.Path.GetFileName(file)));
        }
        foreach (string child in Directory.GetDirectories(source))
            CopySavedDirectory(child, PathIn(destination, System.IO.Path.GetFileName(child)));
    }

    private static void DeleteManaged(string path)
    {
        if (!Directory.Exists(path))
            return;
        RequireManaged(path);
        DeleteLegacy(path);
    }

    private static void DeleteLegacy(string path)
    {
        string parent = System.IO.Path.GetDirectoryName(path);
        if (!String.Equals(System.IO.Path.GetFileName(parent), "Translation", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Setup cannot remove a folder outside Translation.");
        CheckRemovalTree(path);
        Directory.Delete(path, true);
    }

    private static void CheckRemovalTree(string path)
    {
        RejectReparsePoint(path);
        foreach (string file in Directory.GetFiles(path))
            RejectReparsePoint(file);
        foreach (string sub in Directory.GetDirectories(path))
            CheckRemovalTree(sub);
    }

    private sealed class InstallGate : IDisposable
    {
        private readonly Mutex mutex;

        internal InstallGate(string gameFolder)
        {
            byte[] path = Encoding.UTF8.GetBytes(gameFolder.TrimEnd('\\').ToUpperInvariant());
            string identity;
            using (var sha = SHA256.Create())
                identity = BitConverter.ToString(sha.ComputeHash(path));
            mutex = new Mutex(false, "Local\\HoloMahjongEnglish-" + identity);
            try
            {
                if (!mutex.WaitOne(0))
                    throw new InvalidOperationException("Another English setup or launch is in progress.");
            }
            catch (AbandonedMutexException) { }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    private void Materialize(PackageFile file, string gameFolder, string stage, string previous)
    {
        string output = PathIn(stage, file.Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(output));
        string input = file.StockHash == null ? null : PathIn(gameFolder, file.Path);

        if (previous != null && file.Mode != "link")
        {
            string oldFile = PathIn(previous, file.Path);
            if (HashMatches(oldFile, file.TargetHash) &&
                (input == null || !SameFile(oldFile, input)) &&
                CreateHardLink(output, oldFile, IntPtr.Zero))
                return;
        }

        switch (file.Mode)
        {
            case "link":
                if (!CreateHardLink(output, input, IntPtr.Zero))
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error == 5)
                        throw new UnauthorizedAccessException("Windows denied permission to create the links in the game folder.");
                    throw new Win32Exception(error, "Windows could not create the hard link for " + file.Path + ".");
                }
                break;
            case "copy":
                File.Copy(input, output);
                break;
            case "asset":
                File.Copy(PathIn(payloadDirectory, file.Payload), output);
                break;
            case "delta":
                ApplyDelta(input, PathIn(payloadDirectory, file.Payload), output);
                break;
            case "stock-ranges":
                CachedBundleDelta.ApplyStock(input, PathIn(payloadDirectory, file.Payload), output);
                break;
            case "cache-delta":
                CachedBundleDelta.Apply(PathIn(cacheDirectory, file.CachePath), file.CacheHash,
                    PathIn(payloadDirectory, file.Payload), output);
                break;
            default:
                throw new InvalidDataException("Unknown package operation for " + file.Path + ".");
        }
    }

    private void CheckInstalled(string gameFolder, string installed)
    {
        foreach (var file in package.Files)
        {
            string output = PathIn(installed, file.Path);
            VerifyFile(output, file.TargetHash,
                "The installed translation failed verification at " + file.Path +
                ". Rerun setup to repair the translation.");
            if (file.StockHash != null)
            {
                bool shouldBeLinked = file.Mode == "link";
                if (SameFile(output, PathIn(gameFolder, file.Path)) != shouldBeLinked)
                    throw new IOException("Unexpected file link at " + file.Path + ".");
            }
        }
    }

    private static void ApplyDelta(string original, string delta, string output)
    {
        File.Copy(original, output);
        File.SetAttributes(output, FileAttributes.Normal);
        using (var patch = new BinaryReader(File.OpenRead(delta)))
        using (var target = new FileStream(output, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            long length = patch.ReadInt64();
            int ranges = patch.ReadInt32();
            if (length < 0 || length > 1024L * 1024 * 1024 || ranges < 0 ||
                ranges > (patch.BaseStream.Length - 12) / 12)
                throw new InvalidDataException("Invalid translation delta.");
            target.SetLength(length);

            long previousEnd = 0;
            byte[] buffer = new byte[65536];
            for (int i = 0; i < ranges; i++)
            {
                long offset = patch.ReadInt64();
                int remaining = patch.ReadInt32();
                if (offset < previousEnd || offset > length || remaining <= 0 ||
                    remaining > length - offset || remaining > patch.BaseStream.Length - patch.BaseStream.Position)
                    throw new InvalidDataException("Invalid range in a translation delta.");
                previousEnd = offset + remaining;
                target.Position = offset;
                while (remaining > 0)
                {
                    int read = patch.Read(buffer, 0, Math.Min(remaining, buffer.Length));
                    if (read == 0)
                        throw new EndOfStreamException("An extracted translation delta is incomplete.");
                    target.Write(buffer, 0, read);
                    remaining -= read;
                }
            }
            if (patch.BaseStream.Position != patch.BaseStream.Length)
                throw new InvalidDataException("Unexpected trailing data in a translation delta.");
        }
    }

    private static void VerifyFile(string path, string expected, string message)
    {
        if (!HashMatches(path, expected))
            throw new InvalidOperationException(message);
    }

    private static bool HashMatches(string path, string expected)
    {
        if (!File.Exists(path))
            return false;
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
        {
            string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
            return String.Equals(actual, expected, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string PathIn(string root, string relative)
    {
        string path = root;
        RejectReparsePoint(path);
        foreach (string part in relative.Split('/'))
        {
            if (part.Length == 0 || part == "." || part == ".." ||
                part.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("Invalid package path.");
            path = System.IO.Path.Combine(path, part);
            RejectReparsePoint(path);
        }
        return path;
    }

    private static void RejectReparsePoint(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Setup cannot use a symbolic link or junction in the game or patch folder: " + path);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static string CreateShortcut(string translation, string gameFolder, string legacy)
    {
        string exe = PathIn(translation, "HoloMahjong English Setup.exe");
        string args = "--play \"" + gameFolder.TrimEnd('\\') + "\"";
        string icon = PathIn(gameFolder, Player);
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        try
        {
            for (int i = 1; i <= 100; i++)
            {
                string filename = i == 1 ? "HoloMahjong English.lnk" : "HoloMahjong English (" + i + ").lnk";
                string path = PathIn(translation, filename);
                dynamic link = shell.CreateShortcut(path);
                try
                {
                    if (File.Exists(path))
                    {
                        if (String.Equals((string)link.TargetPath, exe, StringComparison.OrdinalIgnoreCase) &&
                            String.Equals((string)link.WorkingDirectory, translation, StringComparison.OrdinalIgnoreCase) &&
                            String.Equals((string)link.Arguments, args, StringComparison.OrdinalIgnoreCase))
                            return path;
                        bool oldShortcut = legacy != null && String.IsNullOrEmpty((string)link.Arguments) &&
                            String.Equals((string)link.TargetPath, PathIn(legacy, Player), StringComparison.OrdinalIgnoreCase);
                        if (!oldShortcut)
                            continue;
                    }
                    link.TargetPath = exe;
                    link.WorkingDirectory = translation;
                    link.Arguments = args;
                    link.Description = "HoloMahjong with the unofficial English fan translation";
                    link.IconLocation = icon + ",0";
                    link.Save();
                    return path;
                }
                finally { Marshal.FinalReleaseComObject(link); }
            }
            throw new IOException("No free filename for the English shortcut.");
        }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    private static bool SameFile(string path, string other)
    {
        using (var a = File.OpenRead(path))
        using (var b = File.OpenRead(other))
        {
            FileInformation left, right;
            if (!GetFileInformationByHandle(a.SafeFileHandle, out left) ||
                !GetFileInformationByHandle(b.SafeFileHandle, out right))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return left.VolumeSerial == right.VolumeSerial &&
                   left.IndexHigh == right.IndexHigh && left.IndexLow == right.IndexLow;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        internal uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr attributes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
