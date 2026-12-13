using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal sealed class ReleaseUpdater
{
    const string Repository = "https://github.com/Geovannisz/Spotify-Radio-Bridge";
    const string AssetPath = "/github-production-release-asset/1491005483/";
    const long AssetLimit = 256L * 1024 * 1024;
    const int ChecksumLimit = 16384;
    internal static readonly Version CurrentVersion = FileVersion();

    internal sealed class AvailableUpdate
    {
        public readonly Version Version;
        public readonly string FileName;
        internal readonly Uri Source;
        internal readonly string Hash;

        internal AvailableUpdate(Version version, string fileName, Uri source, string hash)
        {
            Version = version;
            FileName = fileName;
            Source = source;
            Hash = hash;
        }
    }

    static Version FileVersion()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        return new Version(version.Major, version.Minor, version.Build);
    }

    public static AvailableUpdate Check(CancellationToken cancellation)
    {
        return CheckFrom(CurrentVersion, cancellation);
    }

    static AvailableUpdate CheckFrom(Version current, CancellationToken cancellation)
    {
        var latest = new Uri(Repository + "/releases/latest");
        Version version;
        using (var response = OpenLatest(latest, cancellation))
        {
            Uri tag;
            if (response.StatusCode != HttpStatusCode.Found ||
                !Uri.TryCreate(latest, response.Headers["Location"], out tag))
                throw new InvalidDataException("GitHub did not redirect to a stable release.");
            version = ParseTag(tag);
        }
        if (version <= current) return null;
        string tagName = "v" + version.ToString(3);
        string assetBase = Repository + "/releases/download/" + tagName + "/";
        string file = "SpotifyRadioBridgeSetup-" + tagName + ".exe";
        using (var metadata = new MemoryStream())
        {
            ReadResponse(new Uri(assetBase + "SHA256SUMS-" + tagName + ".txt"), cancellation, (input, length) =>
            {
                if (length > ChecksumLimit) throw new InvalidDataException("The release checksum file is too large.");
                CopyLimited(input, metadata, ChecksumLimit, cancellation);
            });
            var hash = ParseChecksum(new UTF8Encoding(false, true).GetString(metadata.ToArray()), file);
            return new AvailableUpdate(version, file, new Uri(assetBase + file), hash);
        }
    }

    static Version ParseTag(Uri tag)
    {
        string prefix = Repository + "/releases/tag/v";
        string address = tag.AbsoluteUri;
        Version version;
        if (!address.StartsWith(prefix, StringComparison.Ordinal) ||
            !Version.TryParse(address.Substring(prefix.Length), out version) ||
            version.Build < 0 || version.Revision >= 0 || address != prefix + version.ToString(3))
            throw new InvalidDataException("GitHub did not return a stable release version.");
        return version;
    }

    static string ParseChecksum(string text, string file)
    {
        string hash = null;
        using (var reader = new StringReader(text.TrimStart('\uFEFF')))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var item = Regex.Match(line, @"\A([0-9a-fA-F]{64})[ \t]+\*?([^ \t]+)\z", RegexOptions.CultureInvariant);
                if (!item.Success || item.Groups[2].Value != file) continue;
                if (hash != null) throw new InvalidDataException("The release contains duplicate installer checksums.");
                hash = item.Groups[1].Value.ToLowerInvariant();
            }
        }
        if (hash == null) throw new InvalidDataException("The release is missing the installer SHA-256 checksum.");
        return hash;
    }

    public static string Download(AvailableUpdate update, CancellationToken cancellation)
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (String.IsNullOrEmpty(root)) throw new IOException("Windows could not locate the user app data directory.");
        return DownloadTo(update, Path.Combine(root, "SpotifyRadioBridge", "Updates"), cancellation);
    }

    static string DownloadTo(AvailableUpdate update, string root, CancellationToken cancellation)
    {
        string directory = Path.Combine(root, update.Version.ToString(3));
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, update.FileName);
        if (File.Exists(file) && Verify(file, update, cancellation))
            return file;

        string partial = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".partial");
        try
        {
            using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ReadResponse(update.Source, cancellation, (input, length) =>
                    {
                        if (length > AssetLimit) throw new InvalidDataException("The setup file is too large.");
                        var received = CopyLimited(input, output, AssetLimit, cancellation);
                        if (received == 0 || (length >= 0 && length != received))
                            throw new InvalidDataException("The setup download was incomplete.");
                    });
                output.Flush(true);
            }
            if (!Verify(partial, update, cancellation))
                throw new InvalidDataException("The downloaded installer did not pass SHA-256 or version verification.");
            if (File.Exists(file)) File.Replace(partial, file, null);
            else File.Move(partial, file);
            return file;
        }
        finally
        {
            if (File.Exists(partial)) File.Delete(partial);
        }
    }

    public static void Launch(string file, AvailableUpdate update, string arguments)
    {
        MarkAsInternetDownload(file);
        // Keep the verified executable read-only until Windows opens it as an image.
        using (var handle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (!Verify(handle, update, CancellationToken.None))
                throw new InvalidDataException("The installer changed before it could be opened.");
            using (var process = Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file)
            }))
                if (process == null) throw new IOException("Windows could not open the updated setup.");
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, FileShare share, IntPtr attributes,
        FileMode mode, uint flags, IntPtr template);

    static void MarkAsInternetDownload(string path)
    {
        const uint genericWrite = 0x40000000;
        const uint normalFile = 0x80;
        using (var handle = CreateFile(path + ":Zone.Identifier", genericWrite, FileShare.Read,
            IntPtr.Zero, FileMode.Create, normalFile, IntPtr.Zero))
        {
            if (handle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows could not mark the setup as an Internet download.");
            using (var stream = new FileStream(handle, FileAccess.Write))
            {
                byte[] zone = Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                stream.Write(zone, 0, zone.Length);
            }
        }
    }

    static bool Verify(string path, AvailableUpdate update, CancellationToken cancellation)
    {
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            return Verify(stream, update, cancellation);
    }

    static bool Verify(FileStream stream, AvailableUpdate update, CancellationToken cancellation)
    {
        if (stream.Length == 0 || stream.Length > AssetLimit) return false;
        string hash;
        using (var sha = SHA256.Create())
        {
            byte[] buffer = new byte[65536];
            int count;
            while ((count = stream.Read(buffer, 0, buffer.Length)) != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer, 0, count, buffer, 0);
            }
            sha.TransformFinalBlock(new byte[0], 0, 0);
            hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
        }
        if (hash != update.Hash) return false;
        var identity = AssemblyName.GetAssemblyName(stream.Name);
        return identity.Name == "SpotifyRadioBridgeSetup" &&
            identity.Version == new Version(update.Version.Major, update.Version.Minor, update.Version.Build, 0);
    }

    static long CopyLimited(Stream input, Stream output, long limit, CancellationToken cancellation)
    {
        long total = 0;
        byte[] buffer = new byte[65536];
        int count;
        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (count > limit - total) throw new InvalidDataException("GitHub sent more bytes than expected.");
            output.Write(buffer, 0, count);
            total += count;
        }
        return total;
    }

    static bool IsAssetRedirect(Uri uri)
    {
        return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com") &&
            uri.AbsolutePath.StartsWith(AssetPath, StringComparison.Ordinal);
    }

    static HttpWebRequest CreateRequest(Uri url)
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.AllowAutoRedirect = false;
        request.Timeout = 15000;
        request.ReadWriteTimeout = 15000;
        request.UserAgent = "SpotifyRadioBridgeSetup/" + CurrentVersion;
        return request;
    }

    static HttpWebResponse OpenLatest(Uri url, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var request = CreateRequest(url);
        request.Method = "HEAD";
        using (cancellation.Register(request.Abort))
            return (HttpWebResponse)request.GetResponse();
    }

    static void ReadResponse(Uri url, CancellationToken cancellation, Action<Stream, long> read)
    {
        for (int redirects = 0; redirects <= 3; ++redirects)
        {
            cancellation.ThrowIfCancellationRequested();
            var request = CreateRequest(url);
            using (cancellation.Register(request.Abort))
            {
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if (response.StatusCode == HttpStatusCode.OK && IsAssetRedirect(url))
                        {
                            using (var input = response.GetResponseStream()) read(input, response.ContentLength);
                            return;
                        }
                        Uri next;
                        int status = (int)response.StatusCode;
                        if ((status != 301 && status != 302 && status != 303 && status != 307 && status != 308) ||
                            !Uri.TryCreate(url, response.Headers["Location"], out next) || !IsAssetRedirect(next))
                            throw new InvalidDataException("GitHub returned an unexpected update response.");
                        url = next;
                    }
                }
                catch (WebException error)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var response = error.Response as HttpWebResponse;
                    if (response != null)
                    {
                        using (response)
                            throw new IOException("GitHub returned HTTP " + (int)response.StatusCode + ".", error);
                    }
                    throw new IOException("The connection to GitHub could not finish.", error);
                }
            }
        }
        throw new InvalidDataException("GitHub returned too many asset redirects.");
    }

    internal static void SelfTest()
    {
        string latest = Repository + "/releases/tag/v";
        string file = "SpotifyRadioBridgeSetup-v1.9.1.exe";
        string digest = new String('a', 64);
        string valid = digest.ToUpperInvariant() + "  " + file;
        if (ParseTag(new Uri(latest + "1.9.1")) != new Version(1, 9, 1) ||
            ParseChecksum(valid + "\r\n", file) != digest)
            throw new InvalidDataException("Stable version or checksum parsing failed.");
        foreach (string url in new[] { latest + "1.9.1-beta", latest + "01.9.1",
            "https://example.com/releases/tag/v1.9.1", latest + "1.9.1?unexpected=1" })
        {
            try { ParseTag(new Uri(url)); }
            catch (InvalidDataException) { continue; }
            throw new InvalidDataException("An unusable update URL was accepted.");
        }
        foreach (string bad in new[] { valid + "\n" + valid, valid.Replace(file, "other.exe"), "123 " + file })
        {
            try { ParseChecksum(bad, file); }
            catch (InvalidDataException) { continue; }
            throw new InvalidDataException("An unusable checksum was accepted.");
        }
        if (!IsAssetRedirect(new Uri("https://release-assets.githubusercontent.com" + AssetPath + "asset")) ||
            IsAssetRedirect(new Uri("http://release-assets.githubusercontent.com" + AssetPath + "asset")) ||
            IsAssetRedirect(new Uri("https://release-assets.githubusercontent.com.example.com" + AssetPath + "asset")) ||
            IsAssetRedirect(new Uri("https://release-assets.githubusercontent.com:444" + AssetPath + "asset")) ||
            IsAssetRedirect(new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/42/asset")))
            throw new InvalidDataException("Update download origin validation failed.");
        using (var input = new MemoryStream(new byte[3]))
        using (var output = new MemoryStream())
        {
            try { CopyLimited(input, output, 2, CancellationToken.None); }
            catch (InvalidDataException) { return; }
        }
        throw new InvalidDataException("Oversized download was accepted.");
    }
}
