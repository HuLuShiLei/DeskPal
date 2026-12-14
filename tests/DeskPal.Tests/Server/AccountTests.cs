using System.Net;
using System.Net.Http.Json;
using DeskPal.Shared;
using DeskPal.Shared.Api;

namespace DeskPal.Tests.Server;

public sealed class AccountTests : IClassFixture<PresenceHubTests.ServerFactory>
{
    private const string Password = "password123";
    private readonly PresenceHubTests.ServerFactory _factory;

    public AccountTests(PresenceHubTests.ServerFactory factory) => _factory = factory;

    [Fact]
    public async Task Changing_the_password_needs_the_current_one_and_keeps_the_session()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");

        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCodes.CurrentPasswordWrong, http, HttpMethod.Put, "/api/me/password", new ChangePasswordRequest("wrong", "newpassword1"), alice.Token);
        await AssertErrorAsync(HttpStatusCode.BadRequest, ApiErrorCodes.PasswordTooShort, http, HttpMethod.Put, "/api/me/password", new ChangePasswordRequest(Password, "short"), alice.Token);

        using (var changed = await SendAsync(http, HttpMethod.Put, "/api/me/password", new ChangePasswordRequest(Password, "newpassword1"), alice.Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        }

        using (var me = await SendAsync(http, HttpMethod.Get, "/api/me", null, alice.Token))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        }

        await AssertErrorAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.WrongPassword, http, HttpMethod.Post, "/api/auth/login", new LoginRequest(alice.UserName, Password), null);
        using var login = await SendAsync(http, HttpMethod.Post, "/api/auth/login", new LoginRequest(alice.UserName, "newpassword1"), null);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Deleting_the_account_needs_the_password_and_no_owned_rooms_and_removes_the_memberships()
    {
        var http = _factory.CreateClient();
        var alice = await RegisterAsync(http, "alice");
        var bob = await RegisterAsync(http, "bob");
        var room = await ReadAsync<RoomDto>(await SendAsync(http, HttpMethod.Post, "/api/rooms", new CreateRoomRequest("Home"), alice.Token));
        var invite = await ReadAsync<InviteDto>(await SendAsync(http, HttpMethod.Post, $"/api/rooms/{room.Id}/invites", new { }, alice.Token));
        (await SendAsync(http, HttpMethod.Post, "/api/rooms/join", new JoinRoomRequest(invite.Code), bob.Token)).Dispose();

        await AssertErrorAsync(HttpStatusCode.Forbidden, ApiErrorCodes.CurrentPasswordWrong, http, HttpMethod.Post, "/api/me/delete", new DeleteAccountRequest("wrong"), bob.Token);
        await AssertErrorAsync(HttpStatusCode.Conflict, ApiErrorCodes.AccountOwnsRooms, http, HttpMethod.Post, "/api/me/delete", new DeleteAccountRequest(Password), alice.Token);

        using (var deleted = await SendAsync(http, HttpMethod.Post, "/api/me/delete", new DeleteAccountRequest(Password), bob.Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        using (var me = await SendAsync(http, HttpMethod.Get, "/api/me", null, bob.Token))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        }

        await AssertErrorAsync(HttpStatusCode.Unauthorized, ApiErrorCodes.WrongPassword, http, HttpMethod.Post, "/api/auth/login", new LoginRequest(bob.UserName, Password), null);
        var rooms = await ReadAsync<List<RoomDto>>(await SendAsync(http, HttpMethod.Get, "/api/rooms", null, alice.Token));
        Assert.Equal(alice.UserId, Assert.Single(Assert.Single(rooms).Members).UserId);

        // 用户名可以重新注册，新账号不在原来的房间里。
        var again = await ReadAsync<AuthResponse>(await SendAsync(http, HttpMethod.Post, "/api/auth/register", new RegisterRequest(bob.UserName, "bob", Password), null));
        Assert.NotEqual(bob.UserId, again.UserId);
        Assert.Empty(await ReadAsync<List<RoomDto>>(await SendAsync(http, HttpMethod.Get, "/api/rooms", null, again.Token)));
    }

    private static async Task<AuthResponse> RegisterAsync(HttpClient http, string name) =>
        await ReadAsync<AuthResponse>(await SendAsync(http, HttpMethod.Post, "/api/auth/register", new RegisterRequest($"{name}{Guid.NewGuid():N}"[..20], name, Password), null));

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string path, object? body, string? token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: DeskPalJson.Options);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        return await http.SendAsync(request);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        using (response)
        {
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<T>(DeskPalJson.Options))!;
        }
    }

    private static async Task AssertErrorAsync(HttpStatusCode status, string code, HttpClient http, HttpMethod method, string path, object body, string? token)
    {
        using var response = await SendAsync(http, method, path, body, token);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<ApiError>(DeskPalJson.Options))!.Code);
    }
}
