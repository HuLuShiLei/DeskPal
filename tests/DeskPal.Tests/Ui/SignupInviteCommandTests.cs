using System.Net;
using System.Text;
using System.Text.Json;
using DeskPal.Client.Core.Localization;
using DeskPal.Client.Services;
using DeskPal.Client.Ui;

namespace DeskPal.Tests.Ui;

/// <summary>The signup invites page tells some failures apart by data.reason.</summary>
public sealed class SignupInviteCommandTests
{
    public static TheoryData<HttpStatusCode, string?, string?> Failures => new()
    {
        { HttpStatusCode.NotFound, null, "disabled" },
        { HttpStatusCode.Forbidden, """{"code":"auth.notAdmin"}""", "notAdmin" },
        { HttpStatusCode.Conflict, """{"code":"auth.signupCodeUsed"}""", "used" },
        { HttpStatusCode.NotFound, """{"code":"auth.signupCodeInvalid"}""", null },
        { HttpStatusCode.InternalServerError, null, null },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Failures_carry_the_reason_the_page_needs(HttpStatusCode status, string? body, string? reason)
    {
        var settings = new AppSettings { ServerUrl = "https://deskpal.example.com" };
        Uri? requested = null;
        var api = new ApiClient(settings, new Handler(uri =>
        {
            requested = uri;
            return new HttpResponseMessage(status) { Content = body is null ? new StringContent("") : new StringContent(body, Encoding.UTF8, "application/json") };
        }));

        var ex = await Assert.ThrowsAsync<ApiException>(() => api.GetSignupInvitesAsync("used"));
        var result = PanelBridge.SignupInviteFailure(ex);

        Assert.Equal("https://deskpal.example.com/api/admin/signup-invites?status=used", requested?.ToString());
        Assert.False(result.Ok);
        Assert.Equal(reason, result.Data is null ? null : JsonSerializer.SerializeToElement(result.Data).GetProperty("reason").GetString());
        if (reason == "disabled")
        {
            Assert.Equal(Strings.SignupInvite_Disabled, result.Error);
        }
    }

    private sealed class Handler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request.RequestUri!));
    }
}
