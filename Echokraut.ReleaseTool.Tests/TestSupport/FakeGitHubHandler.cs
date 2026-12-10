using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Echokraut.ReleaseTool.Tests.TestSupport;

internal sealed record RecordedRequest(
    HttpMethod Method,
    string Url,
    IReadOnlyDictionary<string, string> Headers,
    string? ContentType,
    byte[] Body)
{
    public string BodyText => Encoding.UTF8.GetString(Body);

    public JsonObject BodyJson => (JsonObject)JsonNode.Parse(BodyText)!;

    public bool IsWrite => Method != HttpMethod.Get && Method != HttpMethod.Head;
}

internal sealed class FakeGitHubHandler : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = new(StringComparer.Ordinal);

    public List<RecordedRequest> Requests { get; } = [];

    public void On(HttpMethod method, string url, HttpStatusCode status, string body = "", string? link = null) =>
        _routes[$"{method} {url}"] = () =>
        {
            var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (link != null)
                response.Headers.Add("Link", link);
            return response;
        };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Add(new RecordedRequest(request.Method, url, headers, request.Content?.Headers.ContentType?.MediaType, body));
        if (!_routes.TryGetValue($"{request.Method} {url}", out var respond))
            throw new InvalidOperationException($"unexpected request {request.Method} {url}");
        return respond();
    }
}
