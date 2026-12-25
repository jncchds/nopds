using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using MimeKit;

namespace Nopds.Tests;

/// <summary>Google's token, revocation and Gmail endpoints inside the test process. Nothing leaves the machine.</summary>
internal sealed class FakeGoogle : HttpMessageHandler
{
    public const string ClientSecret = "GOCSPX-secret-of-the-client";
    public const string RefreshToken = "1//refresh-token-of-the-library";
    public const string SendScope = "https://www.googleapis.com/auth/gmail.send";

    public ConcurrentQueue<MimeMessage> Mails { get; } = new();
    public ConcurrentQueue<Dictionary<string, string>> TokenRequests { get; } = new();
    public ConcurrentQueue<string> Revoked { get; } = new();
    public string Account { get; set; } = "";
    public string Scope { get; set; } = "";

    /// <summary>Answer to a refresh, instead of a token.</summary>
    public (HttpStatusCode Status, string Json)? RefreshAnswer { get; set; }

    /// <summary>Answers to the next mails, instead of taking them.</summary>
    public ConcurrentQueue<(HttpStatusCode Status, string Json)> SendAnswers { get; } = new();

    public bool Hangs { get; set; }

    public void Reset()
    {
        Mails.Clear();
        TokenRequests.Clear();
        Revoked.Clear();
        SendAnswers.Clear();
        RefreshAnswer = null;
        Hangs = false;
        Account = "library@gmail.com";
        Scope = "openid https://www.googleapis.com/auth/userinfo.email " + SendScope;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Hangs)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        var body = await request.Content!.ReadAsByteArrayAsync(ct);
        switch (request.RequestUri!.GetLeftPart(UriPartial.Path))
        {
            case "https://oauth2.googleapis.com/token":
                var form = Form(body);
                TokenRequests.Enqueue(form);
                if (form["client_secret"] != ClientSecret)
                {
                    return Json(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""");
                }

                if (form["grant_type"] == "refresh_token")
                {
                    return RefreshAnswer is { } answer ? Json(answer.Status, answer.Json)
                        : form["refresh_token"] == RefreshToken ? Json(HttpStatusCode.OK, "{\"access_token\":\"access-" + TokenRequests.Count + "\",\"expires_in\":3599,\"token_type\":\"Bearer\"}")
                        : Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
                }

                var claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new { email = Account, email_verified = true }));
                return Json(HttpStatusCode.OK, JsonSerializer.Serialize(new
                {
                    access_token = "access-0", expires_in = 3599, refresh_token = RefreshToken, scope = Scope, token_type = "Bearer", id_token = $"e30.{claims}.c2ln",
                }));
            case "https://oauth2.googleapis.com/revoke":
                Revoked.Enqueue(Form(body)["token"]);
                return Json(HttpStatusCode.OK, "{}");
            case "https://gmail.googleapis.com/upload/gmail/v1/users/me/messages/send":
                Assert.Equal("?uploadType=media", request.RequestUri.Query);
                Assert.Equal("message/rfc822", request.Content.Headers.ContentType!.MediaType);
                Assert.StartsWith("Bearer access-", request.Headers.Authorization!.ToString());
                Assert.Equal(body.Length, request.Content.Headers.ContentLength);
                if (SendAnswers.TryDequeue(out var refusal))
                {
                    return Json(refusal.Status, refusal.Json);
                }

                Mails.Enqueue(await MimeMessage.LoadAsync(new MemoryStream(body), ct));
                return Json(HttpStatusCode.OK, """{"id":"1"}""");
            default:
                throw new InvalidOperationException("Not an address of Google the app should call: " + request.RequestUri);
        }
    }

    // The client factory disposes handlers it no longer uses; this one is shared by the tests.
    protected override void Dispose(bool disposing)
    {
    }

    private static Dictionary<string, string> Form(byte[] body) => QueryHelpers.ParseQuery(Encoding.UTF8.GetString(body)).ToDictionary(p => p.Key, p => p.Value.ToString());

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
