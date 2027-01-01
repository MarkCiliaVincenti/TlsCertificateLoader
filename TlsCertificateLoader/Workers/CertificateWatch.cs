using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using TlsCertificateLoader.Models;

namespace TlsCertificateLoader.Workers;

// Certbot writes numbered archive files before switching the two live symlinks.
// Observe both the live paths and archive writes, including renewals that reuse the key.
internal sealed class CertificateWatch : IDisposable
{
    private readonly object _gate = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Action _reload;
    private readonly Timer _timer;
    private int _retries;
    private bool _disposed;

    internal CertificateWatch(Certificate certificate, Action reload)
    {
        _reload = reload;
        _timer = new Timer(Reload);
        try
        {
            WatchFile(certificate.FullChainPemFilePath);
            WatchFile(certificate.PrivateKeyPemFilePath);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer.Dispose();
        }

        foreach (var watcher in _watchers)
        {
            watcher.Dispose();
        }
    }

    private void WatchFile(string path)
    {
        var directory = Directory.GetParent(path)!;
        Watch(directory.FullName, Path.GetFileName(path));
        if (directory.Parent is { Name: "live", Parent: { } root })
        {
            var archive = Path.Combine(root.FullName, "archive", directory.Name);
            if (Directory.Exists(archive))
            {
                Watch(archive, Path.GetFileNameWithoutExtension(path) + "*" + Path.GetExtension(path));
            }
        }
    }

    private void Watch(string directory, string filter)
    {
        var watcher = new FileSystemWatcher(directory, filter);
        _watchers.Add(watcher);
        watcher.Created += Changed;
        watcher.Changed += Changed;
        watcher.Renamed += Changed;
        watcher.Deleted += Changed;
        watcher.Error += (_, _) => Schedule();
        watcher.EnableRaisingEvents = true;
    }

    private void Changed(object sender, FileSystemEventArgs args) => Schedule();

    private void Schedule()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _retries = 0;
                _timer.Change(200, Timeout.Infinite);
            }
        }
    }

    private void Reload(object? state)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                _reload();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
            {
                // A notification can arrive between replacements. Keep the last working pair.
                if (++_retries <= 5)
                {
                    _timer.Change(500 * _retries, Timeout.Infinite);
                }
                else
                {
                    Trace.TraceWarning("TLS certificate refresh failed. Retaining the last working certificate.");
                }
            }
        }
    }
}
