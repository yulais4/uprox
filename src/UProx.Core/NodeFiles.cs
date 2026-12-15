using Renci.SshNet;
using Renci.SshNet.Common;

namespace UProx.Core;

/// <summary>The node's SSH host key is unknown or differs from the remembered one.</summary>
public sealed class SshHostKeyException : Exception
{
    public string Fingerprint { get; }
    public string? Expected { get; }
    /// <summary>Key algorithm, e.g. "ssh-ed25519".</summary>
    public string KeyType { get; }

    public SshHostKeyException(string fingerprint, string? expected, string keyType)
        : base(expected is null
            ? CoreText.T("Ключ SSH узла ещё не подтверждён.", "The node's SSH host key has not been confirmed yet.")
            : CoreText.T($"Ключ SSH узла изменился! Ожидался {expected}, получен {fingerprint}. Возможна подмена сервера.",
                $"The node's SSH host key has changed! Expected {expected}, got {fingerprint}. The server may be impersonated."))
    {
        Fingerprint = fingerprint;
        Expected = expected;
        KeyType = keyType;
    }
}

/// <summary>
/// File transfer with a Proxmox node over SFTP. The Proxmox API cannot download volumes or upload
/// backups, so these go directly over SSH (the same files the storage content list shows).
/// </summary>
public sealed class NodeFiles : IDisposable
{
    private readonly SftpClient _sftp;

    private NodeFiles(SftpClient sftp) => _sftp = sftp;

    /// <summary>
    /// Connects with a password. <paramref name="hostKey"/> is the remembered SHA256 fingerprint;
    /// when it is null or differs the connection is refused with <see cref="SshHostKeyException"/>.
    /// </summary>
    public static async Task<NodeFiles> ConnectAsync(string host, int port, string user, string password, string? hostKey, CancellationToken ct)
    {
        var info = new PasswordConnectionInfo(host, port, user, password) { Timeout = TimeSpan.FromSeconds(15) };
        var sftp = new SftpClient(info) { OperationTimeout = TimeSpan.FromMinutes(2) };
        string? seen = null;
        var keyType = "";
        sftp.HostKeyReceived += (_, e) =>
        {
            seen = "SHA256:" + e.FingerPrintSHA256;
            keyType = e.HostKeyName;
            e.CanTrust = hostKey != null && string.Equals(seen, hostKey, StringComparison.Ordinal);
        };
        try
        {
            await sftp.ConnectAsync(ct).ConfigureAwait(false);
            return new NodeFiles(sftp);
        }
        catch (SshConnectionException) when (seen != null && seen != hostKey)
        {
            sftp.Dispose();
            throw new SshHostKeyException(seen, hostKey, keyType);
        }
        catch (SshAuthenticationException ex)
        {
            sftp.Dispose();
            throw new UnauthorizedAccessException(CoreText.T("SSH: неверное имя пользователя или пароль.", "SSH: wrong user name or password."), ex);
        }
        catch
        {
            sftp.Dispose();
            throw;
        }
    }

    /// <summary>File size, or null for block devices (LVM / ZFS volumes report 0).</summary>
    public async Task<long?> SizeAsync(string path, CancellationToken ct)
    {
        var a = await _sftp.GetAttributesAsync(path, ct).ConfigureAwait(false);
        return a.IsRegularFile ? a.Size : null;
    }

    public async Task DownloadAsync(string remotePath, Stream target, IProgress<long> progress, CancellationToken ct)
        => await _sftp.DownloadFileAsync(remotePath, target,
            new Progress<DownloadFileProgressReport>(r => progress.Report((long)r.TotalBytesDownloaded)), ct).ConfigureAwait(false);

    /// <summary>Uploads under a temporary name and renames at the end, so Proxmox never lists a half-written file.</summary>
    public async Task UploadAsync(Stream source, string remotePath, IProgress<long> progress, CancellationToken ct)
    {
        if (await _sftp.ExistsAsync(remotePath, ct).ConfigureAwait(false))
            throw new IOException(CoreText.T($"Файл {remotePath} уже есть на узле.", $"File {remotePath} already exists on the node."));
        var dir = remotePath[..(remotePath.LastIndexOf('/') + 1)];
        var temp = dir + ".uprox-upload-" + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            await _sftp.UploadFileAsync(source, temp,
                new Progress<UploadFileProgressReport>(r => progress.Report((long)r.TotalBytesUploaded)), ct).ConfigureAwait(false);
            await _sftp.RenameFileAsync(temp, remotePath, ct).ConfigureAwait(false);
        }
        catch
        {
            await RemoveQuietlyAsync(temp).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Removes a leftover file. A cancelled upload keeps its remote handle open, so when removal fails
    /// the connection is reopened (the server then closes the handle) and removal is tried again.
    /// </summary>
    private async Task RemoveQuietlyAsync(string path)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (attempt > 0)
                {
                    _sftp.Disconnect();
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    await _sftp.ConnectAsync(timeout.Token).ConfigureAwait(false);
                }
                if (!await _sftp.ExistsAsync(path, CancellationToken.None).ConfigureAwait(false)) return;
                await _sftp.DeleteFileAsync(path, CancellationToken.None).ConfigureAwait(false);
                return;
            }
            catch (Exception)
            {
                // Best effort: the hidden .part file may stay behind.
            }
        }
    }

    public void Dispose()
    {
        try
        {
            if (_sftp.IsConnected) _sftp.Disconnect();
        }
        catch (Exception)
        {
            // Closing a broken connection.
        }
        _sftp.Dispose();
    }
}
