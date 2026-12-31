using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using UProx.Core.Json;
using UProx.Core.Models;

namespace UProx.Core;

public enum AuthMode
{
    Ticket,
    ApiToken,
}

/// <summary>Result of the first login step. When <see cref="NeedsTfa"/> is set, call
/// <see cref="ProxmoxClient.CompleteTfaAsync"/> with a second factor.</summary>
public sealed record LoginResult(bool NeedsTfa, bool Totp = false, bool Recovery = false, bool WebAuthn = false, bool Yubico = false);

/// <summary>
/// Thin client for the Proxmox VE REST API (https://pve.proxmox.com/pve-docs/api-viewer/).
/// Supports ticket (password + optional TOTP/recovery code) and API token authentication,
/// and trust-on-first-use pinning of self-signed server certificates.
/// </summary>
public sealed class ProxmoxClient : IDisposable
{
    private readonly HttpClient _http;
    private ServerCertificateInfo? _lastRejected;
    private string? _apiTokenHeader;
    private string? _pendingTfaTicket;

    public string Host { get; }
    public int Port { get; }
    public Uri WebUri { get; }

    /// <summary>SHA-256 fingerprint ("AA:BB:...") accepted even when the OS does not trust the certificate.</summary>
    public string? PinnedFingerprint { get; set; }

    public AuthMode Mode { get; private set; }
    public string? Ticket { get; private set; }
    public string? CsrfToken { get; private set; }
    /// <summary>user@realm (for API tokens: user@realm!tokenid).</summary>
    public string? Username { get; private set; }
    public bool IsAuthenticated => Ticket != null || _apiTokenHeader != null;

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public ProxmoxClient(string host, int port = 8006, string? pinnedFingerprint = null)
    {
        Host = host;
        Port = port;
        PinnedFingerprint = NormalizeFingerprint(pinnedFingerprint);

        var hostPart = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
        WebUri = new Uri($"https://{hostPart}:{port}/");

        var handler = new SocketsHttpHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = ValidateCertificate,
            },
        };
        _http = new HttpClient(handler)
        {
            BaseAddress = new Uri(WebUri, "api2/json/"),
            // Per-request timeouts are applied in SendAsync; uploads must not be limited.
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UProx", "1.0"));
    }

    public void Dispose() => _http.Dispose();

    #region Certificates

    public static string ComputeFingerprint(X509Certificate cert)
    {
        var hex = Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()));
        var sb = new StringBuilder(hex.Length * 3 / 2);
        for (var i = 0; i < hex.Length; i += 2)
        {
            if (i > 0) sb.Append(':');
            sb.Append(hex, i, 2);
        }
        return sb.ToString();
    }

    public static string? NormalizeFingerprint(string? fp)
    {
        if (string.IsNullOrWhiteSpace(fp)) return null;
        var hex = new string(fp.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 64) return fp.Trim().ToUpperInvariant();
        return string.Join(':', Enumerable.Range(0, 32).Select(i => hex.Substring(i * 2, 2)));
    }

    /// <summary>True when the certificate is either trusted by the OS or matches the pinned fingerprint.</summary>
    public bool IsCertificateAcceptable(X509Certificate cert, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        return PinnedFingerprint != null
               && string.Equals(ComputeFingerprint(cert), PinnedFingerprint, StringComparison.OrdinalIgnoreCase);
    }

    private bool ValidateCertificate(object sender, X509Certificate? cert, X509Chain? chain, SslPolicyErrors errors)
    {
        if (cert is null) return false;
        if (IsCertificateAcceptable(cert, errors)) return true;

        var c2 = cert as X509Certificate2 ?? new X509Certificate2(cert);
        _lastRejected = new ServerCertificateInfo(
            c2.Subject, c2.Issuer, c2.NotBefore, c2.NotAfter, ComputeFingerprint(cert), errors.ToString());
        return false;
    }

    #endregion

    #region Transport

    private void ApplyAuth(HttpRequestMessage req)
    {
        if (_apiTokenHeader != null)
        {
            req.Headers.TryAddWithoutValidation("Authorization", _apiTokenHeader);
            return;
        }
        if (Ticket != null)
        {
            req.Headers.TryAddWithoutValidation("Cookie", "PVEAuthCookie=" + Uri.EscapeDataString(Ticket));
            if (req.Method != HttpMethod.Get && CsrfToken != null)
                req.Headers.TryAddWithoutValidation("CSRFPreventionToken", CsrfToken);
        }
    }

    private static string BuildQuery(IEnumerable<KeyValuePair<string, string>> args)
        => string.Join('&', args.Select(a => Uri.EscapeDataString(a.Key) + "=" + Uri.EscapeDataString(a.Value)));

    private async Task<JsonElement?> SendAsync(
        HttpMethod method,
        string path,
        IEnumerable<KeyValuePair<string, string>>? args = null,
        bool authenticate = true,
        CancellationToken ct = default)
    {
        path = path.TrimStart('/');
        HttpContent? content = null;
        if (args != null)
        {
            var list = args.ToList();
            if (list.Count > 0)
            {
                if (method == HttpMethod.Get || method == HttpMethod.Delete)
                    path += (path.Contains('?') ? "&" : "?") + BuildQuery(list);
                else
                    content = new FormUrlEncodedContent(list);
            }
        }

        using var req = new HttpRequestMessage(method, path) { Content = content };
        if (authenticate) ApplyAuth(req);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(RequestTimeout);

        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) when (_lastRejected != null || ex.InnerException is AuthenticationException)
        {
            var info = Interlocked.Exchange(ref _lastRejected, null);
            if (info != null) throw new CertificateNotTrustedException(info, ex);
            throw new ProxmoxApiException(CoreText.T($"Ошибка TLS при подключении к {Host}:{Port}: ", $"TLS error connecting to {Host}:{Port}: ") + (ex.InnerException?.Message ?? ex.Message), null, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new ProxmoxApiException(CoreText.T($"Не удалось подключиться к {Host}:{Port}: ", $"Cannot connect to {Host}:{Port}: ") + ex.Message, null, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new ProxmoxApiException(CoreText.T($"Сервер {Host}:{Port} не ответил вовремя.", $"Server {Host}:{Port} did not respond in time."), null, ex);
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                throw new ProxmoxApiException(BuildErrorMessage(resp, body), resp.StatusCode);

            if (string.IsNullOrWhiteSpace(body)) return null;
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("data", out var data)
                ? data.Clone()
                : null;
        }
    }

    private static string BuildErrorMessage(HttpResponseMessage resp, string body)
    {
        var sb = new StringBuilder();
        var reason = resp.ReasonPhrase;
        if (resp.StatusCode == HttpStatusCode.Unauthorized)
            sb.Append(CoreText.T("Ошибка аутентификации", "Authentication failed"));
        else
            sb.Append(string.IsNullOrWhiteSpace(reason) ? $"HTTP {(int)resp.StatusCode}" : reason.Trim());

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in errors.EnumerateObject())
                    sb.Append('\n').Append(p.Name).Append(": ").Append(ProxmoxJson.ScalarToString(p.Value)?.Trim());
            }
            else if (doc.RootElement.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
            {
                var m = msg.GetString()?.Trim();
                if (!string.IsNullOrEmpty(m) && m != reason?.Trim()) sb.Append('\n').Append(m);
            }
        }
        catch (JsonException)
        {
            // Body is not JSON — the reason phrase is all we have.
        }
        return sb.ToString();
    }

    private static T FromData<T>(JsonElement? data)
    {
        if (data is null || data.Value.ValueKind == JsonValueKind.Null)
            return default!;
        return data.Value.Deserialize<T>(ProxmoxJson.Options)!;
    }

    public async Task<T> GetAsync<T>(string path, IEnumerable<KeyValuePair<string, string>>? query = null, CancellationToken ct = default)
        => FromData<T>(await SendAsync(HttpMethod.Get, path, query, ct: ct).ConfigureAwait(false));

    public async Task<JsonElement?> PostAsync(string path, IEnumerable<KeyValuePair<string, string>>? form = null, CancellationToken ct = default)
        => await SendAsync(HttpMethod.Post, path, form, ct: ct).ConfigureAwait(false);

    public async Task<JsonElement?> PutAsync(string path, IEnumerable<KeyValuePair<string, string>>? form = null, CancellationToken ct = default)
        => await SendAsync(HttpMethod.Put, path, form, ct: ct).ConfigureAwait(false);

    public async Task<JsonElement?> DeleteAsync(string path, IEnumerable<KeyValuePair<string, string>>? query = null, CancellationToken ct = default)
        => await SendAsync(HttpMethod.Delete, path, query, ct: ct).ConfigureAwait(false);

    private static string Seg(string s) => Uri.EscapeDataString(s);

    private static string? AsUpid(JsonElement? data)
        => data is { ValueKind: JsonValueKind.String } d ? d.GetString() : null;

    private static KeyValuePair<string, string> P(string key, string value) => new(key, value);

    private static KeyValuePair<string, string> P(string key, bool value) => new(key, value ? "1" : "0");

    private static KeyValuePair<string, string> P(string key, long value) => new(key, value.ToString(CultureInfo.InvariantCulture));

    #endregion

    #region Authentication

    /// <summary>Realms offered on the login screen. Does not require authentication.</summary>
    public Task<List<AccessDomain>> GetDomainsAsync(CancellationToken ct = default)
        => GetAsyncUnauthenticated<List<AccessDomain>>("access/domains", ct);

    private async Task<T> GetAsyncUnauthenticated<T>(string path, CancellationToken ct)
        => FromData<T>(await SendAsync(HttpMethod.Get, path, authenticate: false, ct: ct).ConfigureAwait(false));

    public async Task<LoginResult> LoginAsync(string username, string realm, string password, CancellationToken ct = default)
    {
        var user = username.Contains('@') ? username.Trim() : $"{username.Trim()}@{realm}";
        ResetAuth();
        var data = await SendAsync(HttpMethod.Post, "access/ticket",
            [P("username", user), P("password", password)], authenticate: false, ct: ct).ConfigureAwait(false);
        return AcceptTicket(data, user);
    }

    /// <param name="kind">"totp", "recovery" or "yubico".</param>
    public async Task<LoginResult> CompleteTfaAsync(string kind, string code, CancellationToken ct = default)
    {
        if (_pendingTfaTicket is null || Username is null)
            throw new InvalidOperationException(CoreText.T("Нет ожидающего второго фактора.", "No pending second factor."));

        var data = await SendAsync(HttpMethod.Post, "access/ticket",
            [P("username", Username), P("tfa-challenge", _pendingTfaTicket), P("password", $"{kind}:{code.Trim()}")],
            authenticate: false, ct: ct).ConfigureAwait(false);
        return AcceptTicket(data, Username);
    }

    /// <summary>Tickets live 2 hours; the web UI renews them every 15 minutes.</summary>
    public async Task RenewTicketAsync(CancellationToken ct = default)
    {
        if (Mode != AuthMode.Ticket || Ticket is null || Username is null) return;
        var data = await SendAsync(HttpMethod.Post, "access/ticket",
            [P("username", Username), P("password", Ticket)], authenticate: false, ct: ct).ConfigureAwait(false);
        AcceptTicket(data, Username);
    }

    /// <param name="tokenId">Full token id: user@realm!tokenname.</param>
    public async Task LoginWithApiTokenAsync(string tokenId, string secret, CancellationToken ct = default)
    {
        ResetAuth();
        Mode = AuthMode.ApiToken;
        Username = tokenId.Trim();
        _apiTokenHeader = $"PVEAPIToken={tokenId.Trim()}={secret.Trim()}";
        try
        {
            await GetVersionAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            ResetAuth();
            throw;
        }
    }

    public void Logout() => ResetAuth();

    private void ResetAuth()
    {
        Mode = AuthMode.Ticket;
        Ticket = null;
        CsrfToken = null;
        _apiTokenHeader = null;
        _pendingTfaTicket = null;
    }

    private LoginResult AcceptTicket(JsonElement? data, string user)
    {
        if (data is not { ValueKind: JsonValueKind.Object } d)
            throw new ProxmoxApiException(CoreText.T("Сервер вернул неожиданный ответ при входе.", "Unexpected login response from the server."));

        var ticket = d.TryGetProperty("ticket", out var t) ? t.GetString() : null;
        var csrf = d.TryGetProperty("CSRFPreventionToken", out var c) ? c.GetString() : null;
        var needTfa = d.TryGetProperty("NeedTFA", out var n) && ProxmoxJson.ScalarToString(n) is "1" or "true";
        if (ticket is null) throw new ProxmoxApiException(CoreText.T("Сервер не выдал тикет.", "The server did not issue a ticket."));

        Mode = AuthMode.Ticket;
        Username = d.TryGetProperty("username", out var u) && u.GetString() is { } un ? un : user;

        if (needTfa)
        {
            _pendingTfaTicket = ticket;
            Ticket = null;
            CsrfToken = null;
            return ParseTfaChallenge(ticket);
        }

        _pendingTfaTicket = null;
        Ticket = ticket;
        CsrfToken = csrf;
        return new LoginResult(false);
    }

    private static LoginResult ParseTfaChallenge(string ticket)
    {
        var idx = ticket.IndexOf("!tfa!", StringComparison.Ordinal);
        if (idx < 0) return new LoginResult(true, Totp: true);
        try
        {
            using var doc = JsonDocument.Parse(Uri.UnescapeDataString(ticket[(idx + 5)..]));
            var r = doc.RootElement;
            bool Has(string name) => r.TryGetProperty(name, out var v) && v.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False or JsonValueKind.Null => false,
                JsonValueKind.Array => v.GetArrayLength() > 0,
                JsonValueKind.Number => v.GetDouble() != 0,
                _ => true,
            };
            return new LoginResult(true, Has("totp"), Has("recovery"), Has("webauthn") || Has("u2f"), Has("yubico"));
        }
        catch (JsonException)
        {
            return new LoginResult(true, Totp: true);
        }
    }

    #endregion

    #region Cluster

    public Task<VersionInfo> GetVersionAsync(CancellationToken ct = default)
        => GetAsync<VersionInfo>("version", ct: ct);

    public Task<List<ClusterResource>> GetClusterResourcesAsync(CancellationToken ct = default)
        => GetAsync<List<ClusterResource>>("cluster/resources", ct: ct);

    public Task<List<ClusterStatusItem>> GetClusterStatusAsync(CancellationToken ct = default)
        => GetAsync<List<ClusterStatusItem>>("cluster/status", ct: ct);

    public Task<List<TaskInfo>> GetClusterTasksAsync(CancellationToken ct = default)
        => GetAsync<List<TaskInfo>>("cluster/tasks", ct: ct);

    /// <summary>Next free VMID.</summary>
    public async Task<int> GetNextIdAsync(CancellationToken ct = default)
        => int.Parse(await GetAsync<string>("cluster/nextid", ct: ct).ConfigureAwait(false), CultureInfo.InvariantCulture);

    #endregion

    #region Nodes

    public Task<NodeStatus> GetNodeStatusAsync(string node, CancellationToken ct = default)
        => GetAsync<NodeStatus>($"nodes/{Seg(node)}/status", ct: ct);

    public Task<List<RrdPoint>> GetNodeRrdAsync(string node, RrdTimeframe timeframe, CancellationToken ct = default)
        => GetAsync<List<RrdPoint>>($"nodes/{Seg(node)}/rrddata",
            [P("timeframe", timeframe.ToString().ToLowerInvariant()), P("cf", "AVERAGE")], ct);

    /// <param name="command">"reboot" or "shutdown".</param>
    public async Task NodePowerAsync(string node, string command, CancellationToken ct = default)
        => await PostAsync($"nodes/{Seg(node)}/status", [P("command", command)], ct).ConfigureAwait(false);

    /// <summary>Bulk start/stop of all guests on a node. Returns the task UPID.</summary>
    public async Task<string?> NodeBulkAsync(string node, string action, CancellationToken ct = default)
        => AsUpid(await PostAsync($"nodes/{Seg(node)}/{action}", ct: ct).ConfigureAwait(false));

    public Task<List<NodeStorage>> GetNodeStoragesAsync(string node, string? content = null, CancellationToken ct = default)
        => GetAsync<List<NodeStorage>>($"nodes/{Seg(node)}/storage",
            content is null ? null : [P("content", content)], ct);

    public Task<List<NetworkInterface>> GetNodeNetworkAsync(string node, CancellationToken ct = default)
        => GetAsync<List<NetworkInterface>>($"nodes/{Seg(node)}/network", ct: ct);

    public Task<List<NodeService>> GetNodeServicesAsync(string node, CancellationToken ct = default)
        => GetAsync<List<NodeService>>($"nodes/{Seg(node)}/services", ct: ct);

    /// <param name="action">start, stop, restart, reload.</param>
    public async Task<string?> NodeServiceActionAsync(string node, string service, string action, CancellationToken ct = default)
        => AsUpid(await PostAsync($"nodes/{Seg(node)}/services/{Seg(service)}/{action}", ct: ct).ConfigureAwait(false));

    #endregion

    #region Guests

    private static string GuestPath(string node, GuestKind kind, int vmid)
        => $"nodes/{Seg(node)}/{kind.ApiSegment()}/{vmid}";

    public Task<GuestStatus> GetGuestStatusAsync(string node, GuestKind kind, int vmid, CancellationToken ct = default)
        => GetAsync<GuestStatus>($"{GuestPath(node, kind, vmid)}/status/current", ct: ct);

    public Task<List<RrdPoint>> GetGuestRrdAsync(string node, GuestKind kind, int vmid, RrdTimeframe timeframe, CancellationToken ct = default)
        => GetAsync<List<RrdPoint>>($"{GuestPath(node, kind, vmid)}/rrddata",
            [P("timeframe", timeframe.ToString().ToLowerInvariant()), P("cf", "AVERAGE")], ct);

    /// <summary>Guest configuration as key → value strings.</summary>
    public async Task<Dictionary<string, string>> GetGuestConfigAsync(string node, GuestKind kind, int vmid, CancellationToken ct = default)
    {
        var data = await SendAsync(HttpMethod.Get, $"{GuestPath(node, kind, vmid)}/config", ct: ct).ConfigureAwait(false);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (data is { ValueKind: JsonValueKind.Object } d)
        {
            foreach (var p in d.EnumerateObject())
                result[p.Name] = ProxmoxJson.ScalarToString(p.Value) ?? "";
        }
        return result;
    }

    /// <summary>Updates config options. Values of null delete the option.</summary>
    public async Task UpdateGuestConfigAsync(string node, GuestKind kind, int vmid, IDictionary<string, string?> values, CancellationToken ct = default)
    {
        var form = values.Where(v => v.Value != null).Select(v => P(v.Key, v.Value!)).ToList();
        var deletes = values.Where(v => v.Value == null).Select(v => v.Key).ToList();
        if (deletes.Count > 0) form.Add(P("delete", string.Join(',', deletes)));
        await PutAsync($"{GuestPath(node, kind, vmid)}/config", form, ct).ConfigureAwait(false);
    }

    /// <summary>Options with changes that apply only after a restart (GET …/pending).</summary>
    public async Task<List<PendingOption>> GetGuestPendingAsync(string node, GuestKind kind, int vmid, CancellationToken ct = default)
    {
        var data = await SendAsync(HttpMethod.Get, $"{GuestPath(node, kind, vmid)}/pending", ct: ct).ConfigureAwait(false);
        var result = new List<PendingOption>();
        if (data is not { ValueKind: JsonValueKind.Array } list) return result;
        foreach (var e in list.EnumerateArray())
        {
            string? S(string name) => e.TryGetProperty(name, out var v) ? ProxmoxJson.ScalarToString(v) : null;
            var key = S("key");
            if (string.IsNullOrEmpty(key)) continue;
            result.Add(new PendingOption(key, S("value"), S("pending"), S("delete") is "1" or "2"));
        }
        return result;
    }

    /// <summary>Grows a disk (PUT …/resize). <paramref name="size"/> is like "+10G". Returns the task UPID when the server runs it as a task.</summary>
    public async Task<string?> ResizeGuestDiskAsync(string node, GuestKind kind, int vmid, string disk, string size, CancellationToken ct = default)
    {
        var data = await PutAsync($"{GuestPath(node, kind, vmid)}/resize", new[] { P("disk", disk), P("size", size) }, ct).ConfigureAwait(false);
        return data is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;
    }

    /// <summary>
    /// IP addresses of a guest: via the QEMU guest agent for VMs, via /interfaces for containers.
    /// Returns lines like "eth0: 192.168.1.5/24". Empty when unavailable (agent not running etc.).
    /// </summary>
    public async Task<List<string>> GetGuestAddressesAsync(string node, GuestKind kind, int vmid, CancellationToken ct = default)
    {
        var result = new List<string>();
        try
        {
            if (kind == GuestKind.Qemu)
            {
                var data = await SendAsync(HttpMethod.Get, $"{GuestPath(node, kind, vmid)}/agent/network-get-interfaces", ct: ct).ConfigureAwait(false);
                if (data is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("result", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var iface in list.EnumerateArray())
                    {
                        var name = iface.TryGetProperty("name", out var n) ? n.GetString() : "?";
                        if (name == "lo" || name?.StartsWith("Loopback", StringComparison.OrdinalIgnoreCase) == true) continue;
                        if (!iface.TryGetProperty("ip-addresses", out var ips) || ips.ValueKind != JsonValueKind.Array) continue;
                        foreach (var ip in ips.EnumerateArray())
                        {
                            var addr = ip.TryGetProperty("ip-address", out var a) ? a.GetString() : null;
                            if (string.IsNullOrEmpty(addr) || addr.StartsWith("fe80", StringComparison.OrdinalIgnoreCase) || addr.StartsWith("127.", StringComparison.Ordinal) || addr == "::1") continue;
                            var prefix = ip.TryGetProperty("prefix", out var p) ? ProxmoxJson.ScalarToString(p) : null;
                            result.Add($"{name}: {addr}{(prefix != null ? "/" + prefix : "")}");
                        }
                    }
                }
            }
            else
            {
                var data = await SendAsync(HttpMethod.Get, $"{GuestPath(node, kind, vmid)}/interfaces", ct: ct).ConfigureAwait(false);
                if (data is { ValueKind: JsonValueKind.Array } list)
                {
                    foreach (var iface in list.EnumerateArray())
                    {
                        var name = iface.TryGetProperty("name", out var n) ? n.GetString() : "?";
                        if (name == "lo") continue;
                        foreach (var key in new[] { "inet", "inet6" })
                        {
                            if (iface.TryGetProperty(key, out var v) && v.GetString() is { Length: > 0 } addr && !addr.StartsWith("fe80", StringComparison.OrdinalIgnoreCase))
                                result.Add($"{name}: {addr}");
                        }
                    }
                }
            }
        }
        catch (ProxmoxApiException ex) when (ex is not CertificateNotTrustedException && !ex.IsUnauthorized)
        {
            // Guest agent not configured / not running — addresses are simply unknown.
        }
        return result;
    }

    /// <param name="action">start, stop, shutdown, reboot, reset, suspend, resume.</param>
    public async Task<string?> GuestActionAsync(string node, GuestKind kind, int vmid, string action, CancellationToken ct = default)
        => AsUpid(await PostAsync($"{GuestPath(node, kind, vmid)}/status/{action}", ct: ct).ConfigureAwait(false));

    /// <summary>Suspends a VM to disk (hibernate).</summary>
    public async Task<string?> HibernateAsync(string node, int vmid, CancellationToken ct = default)
        => AsUpid(await PostAsync($"{GuestPath(node, GuestKind.Qemu, vmid)}/status/suspend", [P("todisk", true)], ct).ConfigureAwait(false));

    /// <summary>Turns a stopped guest into a template (cannot be undone).</summary>
    public async Task<string?> ConvertToTemplateAsync(string node, GuestKind kind, int vmid, CancellationToken ct = default)
        => AsUpid(await PostAsync($"{GuestPath(node, kind, vmid)}/template", ct: ct).ConfigureAwait(false));

    public async Task<string?> CloneGuestAsync(string node, GuestKind kind, int vmid, int newId, string? name, bool full,
        string? target = null, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>> { P("newid", newId) };
        if (!string.IsNullOrWhiteSpace(name)) form.Add(P(kind == GuestKind.Qemu ? "name" : "hostname", name.Trim()));
        form.Add(P("full", full));
        if (!string.IsNullOrEmpty(target)) form.Add(P("target", target));
        return AsUpid(await PostAsync($"{GuestPath(node, kind, vmid)}/clone", form, ct).ConfigureAwait(false));
    }

    public async Task<string?> MigrateGuestAsync(string node, GuestKind kind, int vmid, string target, bool online, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>> { P("target", target) };
        if (online) form.Add(kind == GuestKind.Qemu ? P("online", true) : P("restart", true));
        return AsUpid(await PostAsync($"{GuestPath(node, kind, vmid)}/migrate", form, ct).ConfigureAwait(false));
    }

    public async Task<string?> DeleteGuestAsync(string node, GuestKind kind, int vmid, bool purge, CancellationToken ct = default)
        => AsUpid(await DeleteAsync(GuestPath(node, kind, vmid),
            purge ? [P("purge", true), P("destroy-unreferenced-disks", true)] : null, ct).ConfigureAwait(false));

    public Task<List<Snapshot>> GetSnapshotsAsync(string node, GuestKind kind, int vmid, CancellationToken ct = default)
        => GetAsync<List<Snapshot>>($"{GuestPath(node, kind, vmid)}/snapshot", ct: ct);

    public async Task<string?> CreateSnapshotAsync(string node, GuestKind kind, int vmid, string name, string? description, bool includeRam, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>> { P("snapname", name) };
        if (!string.IsNullOrWhiteSpace(description)) form.Add(P("description", description));
        if (kind == GuestKind.Qemu && includeRam) form.Add(P("vmstate", true));
        return AsUpid(await PostAsync($"{GuestPath(node, kind, vmid)}/snapshot", form, ct).ConfigureAwait(false));
    }

    public async Task<string?> RollbackSnapshotAsync(string node, GuestKind kind, int vmid, string name, CancellationToken ct = default)
        => AsUpid(await PostAsync($"{GuestPath(node, kind, vmid)}/snapshot/{Seg(name)}/rollback", ct: ct).ConfigureAwait(false));

    public async Task<string?> DeleteSnapshotAsync(string node, GuestKind kind, int vmid, string name, CancellationToken ct = default)
        => AsUpid(await DeleteAsync($"{GuestPath(node, kind, vmid)}/snapshot/{Seg(name)}", ct: ct).ConfigureAwait(false));

    /// <param name="mode">snapshot, suspend or stop.</param>
    public async Task<string?> BackupGuestAsync(string node, int vmid, string storage, string mode, string compress, string? notes, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            P("vmid", vmid), P("storage", storage), P("mode", mode), P("compress", compress),
        };
        if (!string.IsNullOrWhiteSpace(notes)) form.Add(P("notes-template", notes));
        return AsUpid(await PostAsync($"nodes/{Seg(node)}/vzdump", form, ct).ConfigureAwait(false));
    }

    /// <summary>Guest configuration stored inside a backup (GET .../vzdump/extractconfig).</summary>
    public async Task<string> GetBackupConfigAsync(string node, string volId, CancellationToken ct = default)
        => await GetAsync<string>($"nodes/{Seg(node)}/vzdump/extractconfig", [P("volume", volId)], ct).ConfigureAwait(false) ?? "";

    /// <summary>Changes the notes or the protection of a volume (backups).</summary>
    public async Task UpdateVolumeAsync(string node, string storage, string volId, string? notes = null, bool? isProtected = null, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>>();
        if (notes != null) form.Add(P("notes", notes));
        if (isProtected != null) form.Add(P("protected", isProtected.Value));
        await PutAsync($"nodes/{Seg(node)}/storage/{Seg(storage)}/content/{Seg(volId)}", form, ct).ConfigureAwait(false);
    }

    public async Task<string?> RestoreBackupAsync(string node, GuestKind kind, int vmid, string volId, string? storage, bool force, bool start, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>> { P("vmid", vmid) };
        form.Add(P(kind == GuestKind.Qemu ? "archive" : "ostemplate", volId));
        if (kind == GuestKind.Lxc) form.Add(P("restore", true));
        if (!string.IsNullOrEmpty(storage)) form.Add(P("storage", storage));
        if (force) form.Add(P("force", true));
        if (start) form.Add(P("start", true));
        return AsUpid(await PostAsync($"nodes/{Seg(node)}/{kind.ApiSegment()}", form, ct).ConfigureAwait(false));
    }

    #endregion

    #region Storage

    public Task<StorageStatus> GetStorageStatusAsync(string node, string storage, CancellationToken ct = default)
        => GetAsync<StorageStatus>($"nodes/{Seg(node)}/storage/{Seg(storage)}/status", ct: ct);

    public Task<List<RrdPoint>> GetStorageRrdAsync(string node, string storage, RrdTimeframe timeframe, CancellationToken ct = default)
        => GetAsync<List<RrdPoint>>($"nodes/{Seg(node)}/storage/{Seg(storage)}/rrddata",
            [P("timeframe", timeframe.ToString().ToLowerInvariant()), P("cf", "AVERAGE")], ct);

    public Task<List<StorageContentItem>> GetStorageContentAsync(string node, string storage, string? content = null, int? vmid = null, CancellationToken ct = default)
    {
        var q = new List<KeyValuePair<string, string>>();
        if (content != null) q.Add(P("content", content));
        if (vmid != null) q.Add(P("vmid", vmid.Value));
        return GetAsync<List<StorageContentItem>>($"nodes/{Seg(node)}/storage/{Seg(storage)}/content", q, ct);
    }

    public async Task<string?> DeleteVolumeAsync(string node, string storage, string volId, CancellationToken ct = default)
        => AsUpid(await DeleteAsync($"nodes/{Seg(node)}/storage/{Seg(storage)}/content/{Seg(volId)}", ct: ct).ConfigureAwait(false));

    /// <summary>Volume details; "path" is the file or device on the node.</summary>
    public Task<VolumeInfo> GetVolumeInfoAsync(string node, string storage, string volId, CancellationToken ct = default)
        => GetAsync<VolumeInfo>($"nodes/{Seg(node)}/storage/{Seg(storage)}/content/{Seg(volId)}", ct: ct);

    /// <summary>Storage definition from storage.cfg (type, path, ...).</summary>
    public Task<StorageConfig> GetStorageConfigAsync(string storage, CancellationToken ct = default)
        => GetAsync<StorageConfig>($"storage/{Seg(storage)}", ct: ct);

    /// <summary>File name, size and type the node sees at a URL (before download-url).</summary>
    public Task<UrlMetadata> QueryUrlMetadataAsync(string node, string url, bool verifyCertificates, CancellationToken ct = default)
        => GetAsync<UrlMetadata>($"nodes/{Seg(node)}/query-url-metadata",
            [P("url", url), P("verify-certificates", verifyCertificates ? 1 : 0)], ct);

    /// <summary>Lets the node download a file from a URL straight into the storage. Returns the task UPID.</summary>
    public async Task<string?> DownloadUrlToStorageAsync(string node, string storage, string content, string url, string fileName,
        bool verifyCertificates, string? checksumAlgorithm = null, string? checksum = null, string? compression = null, CancellationToken ct = default)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            P("content", content), P("url", url), P("filename", fileName), P("verify-certificates", verifyCertificates ? 1 : 0),
        };
        if (!string.IsNullOrWhiteSpace(checksumAlgorithm) && !string.IsNullOrWhiteSpace(checksum))
        {
            form.Add(P("checksum-algorithm", checksumAlgorithm));
            form.Add(P("checksum", checksum.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(compression)) form.Add(P("compression", compression));
        return AsUpid(await PostAsync($"nodes/{Seg(node)}/storage/{Seg(storage)}/download-url", form, ct).ConfigureAwait(false));
    }

    /// <summary>Container templates of the Proxmox catalog, as the node last fetched it (pveam update).</summary>
    public Task<List<ApplianceTemplate>> GetApplianceTemplatesAsync(string node, CancellationToken ct = default)
        => GetAsync<List<ApplianceTemplate>>($"nodes/{Seg(node)}/aplinfo", ct: ct);

    /// <summary>Lets the node download a template of the catalog into the storage; the node verifies the checksum. Returns the task UPID.</summary>
    public async Task<string?> DownloadApplianceTemplateAsync(string node, string storage, string template, CancellationToken ct = default)
        => AsUpid(await PostAsync($"nodes/{Seg(node)}/aplinfo", [P("storage", storage), P("template", template)], ct).ConfigureAwait(false));

    /// <summary>Uploads an ISO image, container template or import image (VM disk, OVA). Returns the task UPID.</summary>
    public async Task<string?> UploadToStorageAsync(string node, string storage, string content, string fileName, Stream data,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(content), "content");
        var stream = new ProgressStreamContent(data, progress);
        stream.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(stream, "filename", fileName);

        using var req = new HttpRequestMessage(HttpMethod.Post, $"nodes/{Seg(node)}/storage/{Seg(storage)}/upload") { Content = form };
        ApplyAuth(req);
        // No request timeout here: uploads of large ISO images take long.
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new ProxmoxApiException(BuildErrorMessage(resp, body), resp.StatusCode);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
    }

    #endregion

    #region Tasks

    public static string NodeFromUpid(string upid)
    {
        // UPID:node:pid:pstart:starttime:type:id:user:
        var parts = upid.Split(':');
        return parts.Length > 1 ? parts[1] : "";
    }

    public Task<TaskStatusInfo> GetTaskStatusAsync(string upid, CancellationToken ct = default)
        => GetAsync<TaskStatusInfo>($"nodes/{Seg(NodeFromUpid(upid))}/tasks/{Seg(upid)}/status", ct: ct);

    public Task<List<TaskLogLine>> GetTaskLogAsync(string upid, int start = 0, int limit = 5000, CancellationToken ct = default)
        => GetAsync<List<TaskLogLine>>($"nodes/{Seg(NodeFromUpid(upid))}/tasks/{Seg(upid)}/log",
            [P("start", start), P("limit", limit)], ct);

    public async Task StopTaskAsync(string upid, CancellationToken ct = default)
        => await DeleteAsync($"nodes/{Seg(NodeFromUpid(upid))}/tasks/{Seg(upid)}", ct: ct).ConfigureAwait(false);

    #endregion

    #region Console

    /// <summary>URL of the built-in noVNC / xterm.js console page (needs the PVEAuthCookie cookie).</summary>
    /// <param name="nodeCommand">Node shell only: "upgrade" runs the package upgrade as in the web UI's Upgrade button.</param>
    public Uri GetConsoleUri(string node, GuestKind? kind, int? vmid, string? name, bool preferXterm = false, string? nodeCommand = null)
    {
        string query;
        if (kind is null && nodeCommand == "upgrade")
        {
            query = $"console=upgrade&{(preferXterm ? "xtermjs" : "novnc")}=1&vmid=0&node={Seg(node)}&resize=scale&cmd=";
        }
        else if (kind is null)
        {
            query = $"console=shell&{(preferXterm ? "xtermjs" : "novnc")}=1&node={Seg(node)}&resize=scale&cmd=";
        }
        else if (kind == GuestKind.Lxc)
        {
            query = $"console=lxc&{(preferXterm ? "xtermjs" : "novnc")}=1&vmid={vmid}&vmname={Seg(name ?? "")}&node={Seg(node)}&resize=scale&cmd=";
        }
        else
        {
            query = $"console=kvm&{(preferXterm ? "xtermjs" : "novnc")}=1&vmid={vmid}&vmname={Seg(name ?? "")}&node={Seg(node)}&resize=scale&cmd=";
        }
        return new Uri(WebUri, "?" + query);
    }


    /// <summary>Starts a VNC proxy on the node for a guest console (kind set) or the node shell (kind null).</summary>
    public async Task<VncProxyInfo> StartVncProxyAsync(string node, GuestKind? kind, int? vmid, CancellationToken ct = default, string? nodeCommand = null)
    {
        var path = kind switch
        {
            null => $"nodes/{Seg(node)}/vncshell",
            GuestKind.Lxc => $"nodes/{Seg(node)}/lxc/{vmid}/vncproxy",
            _ => $"nodes/{Seg(node)}/qemu/{vmid}/vncproxy",
        };
        var args = new List<KeyValuePair<string, string>> { P("websocket", true) };
        // Older qemu-server versions return a usable VNC password only when asked; newer ones ignore the flag.
        if (kind == GuestKind.Qemu) args.Add(P("generate-password", true));
        if (kind is null && !string.IsNullOrEmpty(nodeCommand)) args.Add(P("cmd", nodeCommand));
        var data = await PostAsync(path, args, ct).ConfigureAwait(false);
        var info = FromData<VncProxyInfo>(data) ?? throw new ProxmoxApiException("vncproxy: empty response", null);
        info.WebSocketPath = (kind switch
        {
            null => $"nodes/{Seg(node)}",
            GuestKind.Lxc => $"nodes/{Seg(node)}/lxc/{vmid}",
            _ => $"nodes/{Seg(node)}/qemu/{vmid}",
        }) + $"/vncwebsocket?port={info.Port}&vncticket={Seg(info.Ticket ?? "")}";
        return info;
    }

    /// <summary>Opens the binary WebSocket of a VNC proxy started with <see cref="StartVncProxyAsync"/>.</summary>
    public async Task<System.Net.WebSockets.ClientWebSocket> OpenVncWebSocketAsync(VncProxyInfo info, CancellationToken ct = default)
    {
        var ws = new System.Net.WebSockets.ClientWebSocket();
        ws.Options.AddSubProtocol("binary");
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        ws.Options.RemoteCertificateValidationCallback = ValidateCertificate;
        ws.Options.SetRequestHeader("User-Agent", "UProx/1.0");
        if (_apiTokenHeader != null) ws.Options.SetRequestHeader("Authorization", _apiTokenHeader);
        else if (Ticket != null) ws.Options.SetRequestHeader("Cookie", "PVEAuthCookie=" + Uri.EscapeDataString(Ticket));

        var uri = new UriBuilder(new Uri(WebUri, "api2/json/" + info.WebSocketPath)) { Scheme = "wss" }.Uri;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await ws.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
            return ws;
        }
        catch (Exception ex)
        {
            ws.Dispose();
            var rejected = Interlocked.Exchange(ref _lastRejected, null);
            if (rejected != null) throw new CertificateNotTrustedException(rejected, ex);
            throw new ProxmoxApiException(CoreText.T("Не удалось открыть соединение консоли: ", "Cannot open the console connection: ") + ex.Message, null, ex);
        }
    }

    #endregion
}

/// <summary>Stream content that reports upload progress (0..1).</summary>
internal sealed class ProgressStreamContent : HttpContent
{
    private readonly Stream _source;
    private readonly IProgress<double>? _progress;

    public ProgressStreamContent(Stream source, IProgress<double>? progress)
    {
        _source = source;
        _progress = progress;
    }

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        var buffer = new byte[81920];
        long total = _source.CanSeek ? _source.Length : -1, sent = 0;
        int read;
        while ((read = await _source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            await stream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
            sent += read;
            if (total > 0) _progress?.Report((double)sent / total);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        if (_source.CanSeek)
        {
            length = _source.Length;
            return true;
        }
        length = 0;
        return false;
    }
}
