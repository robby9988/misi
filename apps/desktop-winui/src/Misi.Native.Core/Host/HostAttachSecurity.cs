using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Misi.Native.Core.Host;

/// <summary>An attach configuration error whose message never contains credentials.</summary>
public sealed class HostAttachException : InvalidOperationException
{
    public HostAttachException(string message) : base(message)
    {
    }
}

public static class HostAttachSecurity
{
    public const string SecretEnvironmentVariable = "MISI_ATTACH_SECRET";
    public const string DeprecationWarning =
        "--attach-secret is deprecated because command-line arguments expose the desktop secret. " +
        "Use --attach-secret-stdin or the MISI_ATTACH_SECRET environment variable instead.";

    private const string InvalidUrlMessage =
        "Invalid --attach-url. Use an absolute http or https URL on a local loopback address " +
        "(localhost, 127.0.0.0/8, or [::1]), without user information, a query, or a fragment.";

    public static Uri ParseUrl(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new HostAttachException(InvalidUrlMessage);
        }

        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\' || c == '?' || c == '#')
            {
                throw new HostAttachException(InvalidUrlMessage);
            }
        }

        int authorityStart;
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            authorityStart = 7;
        }
        else if (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            authorityStart = 8;
        }
        else
        {
            throw new HostAttachException(InvalidUrlMessage);
        }

        var pathStart = value.IndexOf('/', authorityStart);
        var authority = pathStart < 0 ? value[authorityStart..] : value[authorityStart..pathStart];
        if (authority.Length == 0 || authority.Contains('@'))
        {
            throw new HostAttachException(InvalidUrlMessage);
        }

        string host;
        string portSuffix;
        if (authority[0] == '[')
        {
            var close = authority.IndexOf(']');
            if (close < 0)
            {
                throw new HostAttachException(InvalidUrlMessage);
            }
            host = authority[..(close + 1)];
            portSuffix = authority[(close + 1)..];
        }
        else
        {
            var colon = authority.IndexOf(':');
            host = colon < 0 ? authority : authority[..colon];
            portSuffix = colon < 0 ? string.Empty : authority[colon..];
        }

        if (!IsAllowedHost(host))
        {
            throw new HostAttachException(InvalidUrlMessage);
        }

        if (portSuffix.Length > 0)
        {
            var portText = portSuffix[1..];
            if (portSuffix[0] != ':' || portText.Length is < 1 or > 5
                || !portText.All(c => c is >= '0' and <= '9')
                || !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                || port is < 1 or > 65535)
            {
                throw new HostAttachException(InvalidUrlMessage);
            }
        }

        var normalized = value.EndsWith('/') ? value : value + "/";
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
        {
            throw new HostAttachException(InvalidUrlMessage);
        }

        ValidateParsedUri(uri);
        return uri;
    }

    public static Uri ValidateUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ParseUrl(uri.OriginalString);
        return uri;
    }

    public static Uri ValidateRequestUri(Uri baseUri, Uri requestUri)
    {
        if (!requestUri.IsAbsoluteUri
            || !string.Equals(baseUri.Scheme, requestUri.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(baseUri.Host, requestUri.Host, StringComparison.OrdinalIgnoreCase)
            || baseUri.Port != requestUri.Port
            || !string.IsNullOrEmpty(requestUri.UserInfo))
        {
            throw new HostAttachException(InvalidUrlMessage);
        }
        return requestUri;
    }

    private static void ValidateParsedUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || !IsAllowedHost(uri.Host))
        {
            throw new HostAttachException(InvalidUrlMessage);
        }
    }

    private static bool IsAllowedHost(string host)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (host.StartsWith('[') && host.EndsWith(']'))
        {
            var inner = host[1..^1];
            return inner.Length > 0
                && inner.All(c => c == ':' || char.IsAsciiHexDigit(c))
                && IPAddress.TryParse(inner, out var ipv6)
                && ipv6.AddressFamily == AddressFamily.InterNetworkV6
                && IPAddress.IsLoopback(ipv6);
        }

        // Accept only canonical dotted-decimal IPv4 to avoid ambiguous numeric host forms.
        var parts = host.Split('.');
        if (parts.Length != 4)
        {
            return false;
        }
        foreach (var part in parts)
        {
            if (part.Length is < 1 or > 3
                || !part.All(c => c is >= '0' and <= '9')
                || (part.Length > 1 && part[0] == '0'))
            {
                return false;
            }
        }

        return IPAddress.TryParse(host, out var ipv4)
            && ipv4.AddressFamily == AddressFamily.InterNetwork
            && string.Equals(ipv4.ToString(), host, StringComparison.Ordinal)
            && IPAddress.IsLoopback(ipv4);
    }

    /// <summary>
    /// Resolves an external attach secret. Explicit stdin takes precedence over
    /// MISI_ATTACH_SECRET, which takes precedence over the deprecated command-line argument.
    /// Standard input is read only when explicitly requested and redirected.
    /// </summary>
    public static string? ResolveSecret(
        string? environmentSecret,
        string? legacySecret,
        bool legacyProvided,
        bool readFromStdin,
        Func<bool> isInputRedirected,
        Func<TextReader> openInput,
        Action<string>? warn = null,
        TimeSpan? stdinTimeout = null)
    {
        if (legacyProvided)
        {
            (warn ?? WriteWarning)(DeprecationWarning);
        }

        string? secret;
        if (readFromStdin)
        {
            if (!isInputRedirected())
            {
                throw new HostAttachException("--attach-secret-stdin requires redirected standard input.");
            }
            secret = ReadSecretWithTimeout(openInput, stdinTimeout ?? TimeSpan.FromSeconds(10));
        }
        else if (!string.IsNullOrEmpty(environmentSecret))
        {
            secret = environmentSecret;
        }
        else
        {
            return legacySecret;
        }

        if (!HostSecret.IsValid(secret))
        {
            throw new HostAttachException("AttachSecret must be a valid 43-character base64url desktop secret.");
        }
        return secret;
    }

    public static void WriteWarning(string warning)
    {
        Trace.TraceWarning(warning);
        try
        {
            Console.Error.WriteLine("Warning: " + warning);
        }
        catch (IOException)
        {
            // Windows GUI applications may not have a console.
        }
        catch (ObjectDisposedException)
        {
            // The redirected output stream may already be closed.
        }
    }

    private static string ReadSecretWithTimeout(Func<TextReader> openInput, TimeSpan timeout)
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.TrySetResult(ReadSecretLine(openInput()));
            }
            catch (HostAttachException ex)
            {
                completion.TrySetException(ex);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
            {
                completion.TrySetException(new HostAttachException("Could not read the attach secret from standard input."));
            }
            catch (Exception)
            {
                completion.TrySetException(new HostAttachException("Could not read the attach secret from standard input."));
            }
        })
        {
            IsBackground = true,
            Name = "Misi attach secret reader",
        };
        thread.Start();

        try
        {
            if (!completion.Task.Wait(timeout))
            {
                // Observe a later failure from the abandoned background read.
                _ = completion.Task.ContinueWith(
                    task => { _ = task.Exception; },
                    CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                throw new HostAttachException("Timed out waiting for the attach secret on standard input.");
            }
            return completion.Task.GetAwaiter().GetResult();
        }
        catch (AggregateException)
        {
            throw completion.Task.Exception?.InnerException as HostAttachException
                ?? new HostAttachException("Could not read the attach secret from standard input.");
        }
    }

    private static string ReadSecretLine(TextReader reader)
    {
        var buffer = new StringBuilder();
        while (true)
        {
            var next = reader.Read();
            if (next < 0 || next == '\n')
            {
                break;
            }
            buffer.Append((char)next);
            if (buffer.Length > 45)
            {
                throw new HostAttachException("AttachSecret must be a valid 43-character base64url desktop secret.");
            }
        }

        var line = buffer.ToString();
        if (line.StartsWith('\uFEFF'))
        {
            line = line[1..];
        }
        if (line.EndsWith('\r'))
        {
            line = line[..^1];
        }
        return line;
    }
}
