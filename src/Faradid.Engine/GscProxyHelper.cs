using System;
using System.Net;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faradid.Engine;

public static class GscProxyHelper
{
    public static SocketsHttpHandler CreateHttpMessageHandler(IConfiguration config, ILogger? logger = null)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15)
        };

        var proxyUrl = FirstNonEmpty(
            Environment.GetEnvironmentVariable("FARADID_GSC_PROXY_URL"),
            config["GoogleSearchConsole:ProxyUrl"]);

        if (string.IsNullOrWhiteSpace(proxyUrl))
        {
            return handler;
        }

        if (!Uri.TryCreate(proxyUrl.Trim(), UriKind.Absolute, out var proxyUri) ||
            (proxyUri.Scheme != Uri.UriSchemeHttp &&
             proxyUri.Scheme != Uri.UriSchemeHttps &&
             !proxyUri.Scheme.Equals("socks5", StringComparison.OrdinalIgnoreCase) &&
             !proxyUri.Scheme.Equals("socks4", StringComparison.OrdinalIgnoreCase)))
        {
            logger?.LogError("Invalid GoogleSearchConsole:ProxyUrl configured ('{ProxyUrl}'). Supported schemes: http, https, socks5, socks4.", proxyUrl);
            return handler;
        }

        var username = FirstNonEmpty(
            Environment.GetEnvironmentVariable("FARADID_GSC_PROXY_USER"),
            config["GoogleSearchConsole:ProxyUsername"]);

        var password = FirstNonEmpty(
            Environment.GetEnvironmentVariable("FARADID_GSC_PROXY_PASS"),
            config["GoogleSearchConsole:ProxyPassword"]);

        var webProxy = new WebProxy(proxyUri)
        {
            BypassProxyOnLocal = true
        };

        if (!string.IsNullOrWhiteSpace(username))
        {
            webProxy.Credentials = new NetworkCredential(username.Trim(), password ?? string.Empty);
        }
        else if (!string.IsNullOrWhiteSpace(proxyUri.UserInfo))
        {
            var parts = proxyUri.UserInfo.Split(':', 2);
            var user = Uri.UnescapeDataString(parts[0]);
            var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
            webProxy.Credentials = new NetworkCredential(user, pass);
        }

        handler.Proxy = webProxy;
        handler.UseProxy = true;
        logger?.LogInformation("Configured outbound GSC proxy ({Scheme}://{Host}:{Port}).", proxyUri.Scheme, proxyUri.Host, proxyUri.Port);
        return handler;
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v)) return v;
        }
        return null;
    }
}
