using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MonitoringDisplay.DiscordVoice;

/// <summary>The user refused access in the window of Discord.</summary>
sealed class AccessDeniedException(string message) : Exception(message);

/// <summary>
/// Access to the voice data. The first time Discord shows its own window; then the token is kept
/// in the plugin's folder, encrypted for the Windows user, and prolonged before its 7 days end.
///
/// The application is a public client: the exchange is protected by PKCE, there is no secret.
/// Discord lets in only the owner and the testers of an application it has not approved.
/// </summary>
sealed class Access(string application, string folder, Action<string> log)
{
    static readonly string[] Scopes = ["identify", "rpc", "rpc.voice.read"];
    static readonly TimeSpan Ahead = TimeSpan.FromDays(3);

    readonly string _file = Path.Combine(folder, "token.bin");

    sealed record Token(string Access, string Refresh, DateTime Expires);

    /// <summary>Authenticates the connection, asking the user only if there is no usable token. <paramref name="asking"/> is called before that.</summary>
    public async Task AuthenticateAsync(RpcClient client, Action asking, CancellationToken token)
    {
        var saved = Read();
        if (saved != null && saved.Expires - DateTime.UtcNow < Ahead) saved = await RefreshAsync(saved, token);
        if (saved != null)
        {
            try { await SignInAsync(client, saved, token); return; }
            catch (RpcException ex) { log("токен не принят: " + ex.Message); }

            // отозванный токен: продление либо даст новый, либо откажет, и тогда спросит Discord
            saved = await RefreshAsync(saved, token);
            if (saved != null)
                try { await SignInAsync(client, saved, token); return; }
                catch (RpcException ex) { log("токен не принят: " + ex.Message); }
        }

        asking();
        string verifier = Base64(RandomNumberGenerator.GetBytes(48));
        string challenge = Base64(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        JsonElement answer;
        try
        {
            answer = await client.CommandAsync("AUTHORIZE", new { client_id = application, scopes = Scopes, code_challenge = challenge, code_challenge_method = "S256" },
                                               token, limit: Timeout.InfiniteTimeSpan);
        }
        catch (RpcException ex) { throw new AccessDeniedException(ex.Message); }

        var fresh = await RequestAsync(new()
        {
            ["grant_type"] = "authorization_code", ["code"] = answer.Text("code") ?? "", ["code_verifier"] = verifier, ["redirect_uri"] = "http://127.0.0.1"
        }, token) ?? throw new AccessDeniedException("Discord не выдал токен");
        await SignInAsync(client, fresh, token);
        log("доступ получен");
    }

    static Task SignInAsync(RpcClient client, Token saved, CancellationToken token) =>
        client.CommandAsync("AUTHENTICATE", new { access_token = saved.Access }, token);

    async Task<Token?> RefreshAsync(Token old, CancellationToken token) =>
        await RequestAsync(new() { ["grant_type"] = "refresh_token", ["refresh_token"] = old.Refresh }, token);

    /// <summary>Asks for a token and saves it; null if Discord refused. A network failure throws, so that it does not cost the saved token.</summary>
    async Task<Token?> RequestAsync(Dictionary<string, string> fields, CancellationToken token)
    {
        fields["client_id"] = application;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MonitoringDisplay.DiscordVoice/1.0");
        using var answer = await http.PostAsync("https://discord.com/api/oauth2/token", new FormUrlEncodedContent(fields), token);
        if ((int)answer.StatusCode is 400 or 401)
        {
            log($"токен: отказ {(int)answer.StatusCode}");
            return null;
        }
        answer.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(token));
        var root = json.RootElement;
        var fresh = new Token(root.Text("access_token") ?? "", root.Text("refresh_token") ?? "", DateTime.UtcNow.AddSeconds(root.Number("expires_in") ?? 0));
        // прежний refresh_token после продления не действует, поэтому новый пишется сразу
        File.WriteAllBytes(_file, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(fresh), null, DataProtectionScope.CurrentUser));
        return fresh;
    }

    Token? Read()
    {
        try
        {
            return File.Exists(_file)
                ? JsonSerializer.Deserialize<Token>(ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser)) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException)
        {
            log("токен не прочитан: " + ex.Message);
            return null;
        }
    }

    static string Base64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
