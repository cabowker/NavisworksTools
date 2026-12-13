using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;

namespace NavisworksClashGrouping.Updates;

/// <summary>The newest release on GitHub, compared with the version that is running.</summary>
public sealed class UpdateInfo
{
    public Version Current { get; set; }
    public Version Latest { get; set; }
    public bool IsAvailable => Latest > Current;

    /// <summary>The release's .msi, or its page when none is attached.</summary>
    public string DownloadUrl { get; set; }
    public string Notes { get; set; }
    public DateTime? Published { get; set; }
}

/// <summary>
/// Looks for a newer release of the plugin on GitHub. Only asks GitHub which release is the
/// latest; nothing about the user or the model is sent. The repository has to be public.
/// </summary>
public static class UpdateChecker
{
    private const string Repository = "cabowker/NavisworksTools";
    public const string ReleasesUrl = "https://github.com/" + Repository + "/releases";
    private const string ApiUrl = "https://api.github.com/repos/" + Repository + "/releases/latest";

    private static readonly object Gate = new();
    private static bool _started;
    private static volatile UpdateInfo _found;

    /// <summary>The last check that worked, or null.</summary>
    public static UpdateInfo Found => _found;

    /// <summary>Checks once per session in the background. Says nothing if it fails (offline, GitHub down).</summary>
    public static void StartBackgroundCheck()
    {
        lock (Gate)
        {
            if (_started) return;
            _started = true;
        }
        Task.Run(() =>
        {
            try
            {
                var info = Check();
                Logger.Info(info.IsAvailable
                    ? $"Update available: {Show(info.Latest)} (running {Show(info.Current)})."
                    : $"No update: running {Show(info.Current)}, latest is {Show(info.Latest)}.");
            }
            catch (Exception ex)
            {
                Logger.Info($"Background update check failed: {ex.Message}");
            }
        });
    }

    /// <summary>Asks GitHub now. Throws when it can't be reached or has no release.</summary>
    public static UpdateInfo Check()
    {
        return _found = Parse(Get(ApiUrl), CurrentVersion());
    }

    /// <summary>
    /// Downloads the text at <paramref name="url"/> through the PC's proxy settings, then without them
    /// if that gets no answer: looking for a proxy can hang on a network that doesn't have one.
    /// </summary>
    internal static string Get(string url, int timeout = 8000)
    {
        try
        {
            return Get(url, timeout, useProxy: true);
        }
        catch (WebException ex) when (ex.Response == null)
        {
            try
            {
                return Get(url, timeout, useProxy: false);
            }
            catch (WebException direct) when (direct.Response == null)
            {
                Task.Run(() => LogConnection(new Uri(url)));
                throw;
            }
        }
    }

    private static string Get(string url, int timeout, bool useProxy)
    {
        // Navisworks can leave .NET on protocols GitHub no longer accepts.
        var protocols = ServicePointManager.SecurityProtocol;
        ServicePointManager.SecurityProtocol = protocols | SecurityProtocolType.Tls12;

        var request = (HttpWebRequest)WebRequest.Create(url);
        request.UserAgent = "NavisworksTools-Updater"; // GitHub refuses requests without one
        request.Accept = "application/vnd.github+json";
        request.Timeout = request.ReadWriteTimeout = timeout;
        if (!useProxy) request.Proxy = null;
        else if (request.Proxy != null) request.Proxy.Credentials = CredentialCache.DefaultCredentials;

        var clock = Stopwatch.StartNew();
        try
        {
            using var response = request.GetResponse();
            using var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (WebException ex)
        {
            Logger.Info($"Update check {(useProxy ? "with proxy settings" : "without proxy")}: {ex.Status} after " +
                        $"{clock.ElapsedMilliseconds} ms ({ex.Message}) [protocols {protocols}, debugger {Debugger.IsAttached}]");
            // GitHub answers 404 when nothing has been released.
            using var answer = ex.Response as HttpWebResponse;
            if (answer?.StatusCode == HttpStatusCode.NotFound)
                throw new InvalidOperationException("No version has been released on GitHub yet.", ex);
            throw;
        }
    }

    /// <summary>After a check got no answer: logs whether this process can reach GitHub at all.</summary>
    private static void LogConnection(Uri uri)
    {
        var clock = Stopwatch.StartNew();
        string step = "name lookup";
        try
        {
            var addresses = Dns.GetHostAddresses(uri.Host);
            Logger.Info($"Update check: {uri.Host} is {string.Join(", ", addresses.Select(a => a.ToString()))} ({clock.ElapsedMilliseconds} ms).");
            step = "connection";
            clock.Restart();
            using var client = new TcpClient();
            bool done = client.ConnectAsync(uri.Host, uri.Port).Wait(8000);
            Logger.Info($"Update check: {step} to port {uri.Port} {(done ? "works" : "got no answer")} ({clock.ElapsedMilliseconds} ms).");
        }
        catch (Exception ex)
        {
            Logger.Info($"Update check: {step} failed after {clock.ElapsedMilliseconds} ms: {ex.GetBaseException().Message}");
        }
    }

    /// <summary>Reads GitHub's answer. Throws when the release isn't tagged like "v1.0.2".</summary>
    public static UpdateInfo Parse(string json, Version current)
    {
        Release release;
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
            release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);

        if (!Version.TryParse((release?.Tag ?? string.Empty).Trim().TrimStart('v', 'V'), out var latest))
            throw new FormatException($"The latest release has the tag '{release?.Tag}', not a version like v1.0.2.");

        var msi = release.Assets?.FirstOrDefault(a => a?.Name?.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) == true);
        return new UpdateInfo
        {
            Current = Normal(current),
            Latest = Normal(latest),
            DownloadUrl = Trusted(msi?.Url) ?? Trusted(release.Page) ?? ReleasesUrl,
            Notes = string.IsNullOrWhiteSpace(release.Notes) ? "No release notes." : release.Notes.Trim(),
            Published = DateTimeOffset.TryParse(release.Published, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date) ? date.LocalDateTime : null,
        };
    }

    public static Version CurrentVersion() => Assembly.GetExecutingAssembly().GetName().Version;

    /// <summary>"1.0.2", the way versions are written on releases.</summary>
    public static string Show(Version v) => v.Revision > 0 ? v.ToString(4) : Normal(v).ToString(3);

    /// <summary>1.0.2 and 1.0.2.0 are the same version, but Version puts the shorter one first.</summary>
    private static Version Normal(Version v)
        => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    /// <summary>The link gets opened by Windows, so only let a GitHub web address through.</summary>
    private static string Trusted(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
           string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ? uri.AbsoluteUri : null;

    [DataContract]
    private sealed class Release
    {
        [DataMember(Name = "tag_name")] public string Tag { get; set; }
        [DataMember(Name = "html_url")] public string Page { get; set; }
        [DataMember(Name = "body")] public string Notes { get; set; }
        [DataMember(Name = "published_at")] public string Published { get; set; }
        [DataMember(Name = "assets")] public List<Asset> Assets { get; set; }
    }

    [DataContract]
    private sealed class Asset
    {
        [DataMember(Name = "name")] public string Name { get; set; }
        [DataMember(Name = "browser_download_url")] public string Url { get; set; }
    }
}
