using System;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace MonitoringDisplay;

/// <summary>A release newer than this build, with what is needed to install it.</summary>
/// <param name="Notes">The release text, cut down for reading inside the program.</param>
/// <param name="ExeUrl">The program file attached to the release, if there is one.</param>
/// <param name="Sha256">Its digest as GitHub reports it, lower-case hex; null if absent.</param>
public sealed record Release(Version Version, string Page, string Notes, string? ExeUrl, string? Sha256, long Size);

/// <summary>
/// Asks GitHub once, at startup, whether a release newer than this build exists. The same
/// scheme as Rimlight 1.14.0 (Docs/Решения.md, «Проверка обновлений на GitHub»).
///
/// The releases API rather than the tag list: it answers with the one release marked
/// latest, skipping drafts and pre-releases without any of that having to be decided here.
/// Sixty unauthenticated calls an hour is the published limit, and this makes one per run.
/// The notes, the file and its digest come in the same answer, so installing costs no
/// further API call.
/// </summary>
public static class UpdateCheck
{
    /// <summary>The releases API; a sandbox run may point it at a local server (<see cref="Updater.ApiArg"/>).</summary>
    public static string Api { get; set; } = "https://api.github.com/repos/Wa1den/MonitoringDisplay/releases/latest";

    /// <summary>Where to send the user if the answer carried no link of its own.</summary>
    const string Page = "https://github.com/Wa1den/MonitoringDisplay/releases/latest";

    /// <summary>The asset the release uploads; the name is fixed by gh release create.</summary>
    public const string ExeAsset = "MonitoringDisplay.exe";

    /// <summary>
    /// Long enough for a slow connection, short enough that a black hole is not waited on.
    /// Nothing is waiting for the answer, but a socket left open for minutes is still a
    /// socket left open.
    /// </summary>
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static Version Current =>
        typeof(UpdateCheck).Assembly.GetName().Version is Version v ? Three(v) : new Version(0, 0, 0);

    public static string UserAgent => "MonitoringDisplay/" + Current;

    /// <summary>
    /// The newer release, or null, which covers every way this can fail as well as the
    /// ordinary case of already being up to date. A failed check is not something to tell
    /// the user about: they did not ask a question.
    /// </summary>
    public static async Task<Release?> FindNewerAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Api);

            // без User-Agent GitHub отвечает 403; это имя и попадает в его журнал
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await Http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                Log.Write("обновление", $"проверка не удалась: {(int)response.StatusCode} {response.ReasonPhrase}");
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;

            string tag = Str(root, "tag_name") ?? "";
            string url = Str(root, "html_url") ?? Page;

            if (!TryReadTag(tag, out var latest))
            {
                Log.Write("обновление", "проверка не удалась: тег не разобран: " + tag);
                return null;
            }
            if (latest <= Current) return null;

            string? exeUrl = null, sha = null;
            long size = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    if (!string.Equals(Str(a, "name"), ExeAsset, StringComparison.OrdinalIgnoreCase)) continue;
                    exeUrl = Str(a, "browser_download_url");
                    size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out long n) ? n : 0;

                    // "sha256:<hex>"; у релизов до середины 2025 года его нет
                    string? digest = Str(a, "digest");
                    if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                        sha = digest[7..].Trim().ToLowerInvariant();
                    break;
                }
            }

            return new Release(latest, url, CleanNotes(Str(root, "body") ?? ""), exeUrl, sha, size);
        }
        catch (Exception ex)
        {
            Log.Write("обновление", "проверка не удалась: " + ex.Message);
            return null;
        }
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// The release text is Markdown written for the GitHub page. Inside the program it is
    /// shown as plain text: links keep their words, emphasis marks go. The closing
    /// paragraph about downloading MonitoringDisplay.exe is dropped, since the button below
    /// does exactly that.
    /// </summary>
    internal static string CleanNotes(string body)
    {
        var paragraphs = Regex.Split(body.Replace("\r\n", "\n").Trim(), @"\n\s*\n");
        int count = paragraphs.Length;
        if (count > 1 && paragraphs[^1].Contains(ExeAsset, StringComparison.OrdinalIgnoreCase)) count--;

        var kept = new string[count];
        for (int i = 0; i < count; i++)
        {
            string p = paragraphs[i].Trim();
            p = Regex.Replace(p, @"\[([^\]]+)\]\([^)]*\)", "$1");   // [текст](ссылка) -> текст
            p = Regex.Replace(p, @"(\*\*|__|`)", "");
            p = Regex.Replace(p, @"^#+\s*", "", RegexOptions.Multiline);
            kept[i] = p;
        }
        return string.Join("\n\n", kept);
    }

    /// <summary>
    /// Assembly versions carry four numbers and release tags carry three, and Version
    /// counts a missing fourth as lower than a zero, so 0.15.0 from a tag would read as
    /// older than 0.15.0.0 from the build. Both sides are cut to three.
    /// </summary>
    static Version Three(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    static bool TryReadTag(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        string text = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(text, out var parsed)) return false;
        version = Three(parsed);
        return true;
    }
}
