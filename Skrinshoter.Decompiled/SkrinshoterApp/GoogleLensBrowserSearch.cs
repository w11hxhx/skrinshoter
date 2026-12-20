using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SkrinshoterApp;

internal static class GoogleLensBrowserSearch
{
    private static readonly HttpClient Client = new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(8) };

    internal static bool TryParseLink(string link, out Uri image) =>
        Uri.TryCreate(link, UriKind.Absolute, out image) &&
        (image.Scheme == Uri.UriSchemeHttps || image.Scheme == Uri.UriSchemeHttp) &&
        image.IsDefaultPort && image.UserInfo.Length == 0 && !image.IsLoopback &&
        image.HostNameType == UriHostNameType.Dns && image.Host.Contains(".") &&
        !image.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);

    // These two hosts return a viewer page at /id and the actual bytes at /raw/id.
    internal static Uri DirectImage(Uri link)
    {
        if ((link.Host == "img.xyli.eu" || link.Host == "0xl1r.cfd") &&
            link.Segments.Length == 2 && !link.AbsolutePath.EndsWith("/"))
            return new UriBuilder(link) { Path = "/raw" + link.AbsolutePath }.Uri;
        return link;
    }

    internal static async Task<bool> IsImageAsync(Uri image, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, image);
        request.Headers.UserAgent.ParseAdd("Skrinshoter/1.0");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        var type = response.Content.Headers.ContentType?.MediaType;
        return response.IsSuccessStatusCode && response.Content.Headers.ContentLength != 0 &&
            type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;
    }

    internal static Uri ResultsUrl(Uri image) =>
        new Uri("https://lens.google.com/uploadbyurl?url=" + Uri.EscapeDataString(image.AbsoluteUri));
}
