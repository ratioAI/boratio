using System.Net;
using System.Net.Http.Json;
using Boratio.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Boratio.Client.Services;

/// <summary>A call to the server failed. The message is meant for the user.</summary>
public sealed class ApiException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;

    /// <summary>The server could not be reached at all.</summary>
    public bool Offline => Status is null;
}

/// <summary>Talks to the server's web API. The session cookie travels along by itself.</summary>
public sealed class Api(HttpClient http)
{
    /// <summary>
    /// False while the server does not answer: the last call failed, or the service worker handed
    /// out what it had kept from an earlier visit.
    /// </summary>
    public bool Reachable { get; private set; } = true;

    public Task<T> Get<T>(string url) => Send<T>(() => http.GetAsync(url));

    public Task<T> Post<T>(string url, object? body = null) => Send<T>(() => http.PostAsJsonAsync(url, body ?? new { }));

    public Task<T> Put<T>(string url, object body) => Send<T>(() => http.PutAsJsonAsync(url, body));

    public Task Post(string url) => Send<object?>(() => http.PostAsJsonAsync(url, new { }), expectBody: false);

    public Task Delete(string url) => Send<object?>(() => http.DeleteAsync(url), expectBody: false);

    public async Task<T> Delete<T>(string url) => await Send<T>(() => http.DeleteAsync(url));

    private async Task<T> Send<T>(Func<Task<HttpResponseMessage>> call, bool expectBody = true)
    {
        HttpResponseMessage response;
        try
        {
            response = await call();
        }
        catch (HttpRequestException)
        {
            Reachable = false;
            throw new ApiException("Keine Verbindung zum Server.");
        }
        Reachable = !response.Headers.Contains("X-Boratio-Kept");

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                if (!expectBody || response.StatusCode == HttpStatusCode.NoContent) return default!;
                return (await response.Content.ReadFromJsonAsync<T>())!;
            }

            var message = response.StatusCode == HttpStatusCode.TooManyRequests
                ? "Zu viele Versuche. Bitte warte eine Minute."
                : "Das hat nicht geklappt.";
            try
            {
                if (await response.Content.ReadFromJsonAsync<ErrorDto>() is { Message.Length: > 0 } error) message = error.Message;
            }
            catch (Exception)
            {
                // no readable explanation from the server
            }
            throw new ApiException(message, response.StatusCode);
        }
    }
}

/// <summary>What the server says about itself, asked once. Without an answer it counts as an ordinary server.</summary>
public sealed class ServerSettings(Api api)
{
    private ServerInfo? _info;

    public async Task<ServerInfo> GetAsync()
    {
        if (_info is not null) return _info;
        try
        {
            return _info = await api.Get<ServerInfo>("api/server");
        }
        catch (ApiException)
        {
            return new ServerInfo(AccessCodeRequired: false, Demo: false);
        }
    }
}

/// <summary>The profile this device is signed in with.</summary>
public sealed class Session(Api api, NavigationManager nav, Browser browser)
{
    public MeDto? Me { get; private set; }

    /// <summary>A short message for the start page (for example why a board was closed).</summary>
    public string? Notice { get; set; }

    public void Set(MeDto? me) => Me = me;

    /// <summary>
    /// Makes sure the profile is loaded. Without a profile on this device the app goes to the
    /// welcome page and false comes back. A missing connection is reported as an ApiException.
    /// </summary>
    public async Task<bool> RequireAsync()
    {
        if (Me is not null) return true;
        try
        {
            Me = await api.Get<MeDto>("api/me");
            return true;
        }
        catch (ApiException e) when (e.Status == HttpStatusCode.Unauthorized)
        {
            nav.NavigateTo("willkommen", replace: true);
            return false;
        }
    }

    /// <summary>The server no longer knows this device: back to the welcome page.</summary>
    public void SignedOut()
    {
        Me = null;
        _ = browser.ClearOfflineAsync(); // what was kept for offline use belongs to that profile
        nav.NavigateTo("willkommen", replace: true);
    }
}

/// <summary>The page helpers in wwwroot/js/app.js.</summary>
public sealed class Browser(IJSRuntime js) : IAsyncDisposable
{
    private Task<IJSObjectReference>? _module;

    private Task<IJSObjectReference> Module => _module ??= js.InvokeAsync<IJSObjectReference>("import", "./js/app.js").AsTask();

    public async Task<bool> CopyAsync(string text) => await (await Module).InvokeAsync<bool>("copyText", text);

    public async Task<string> TakeHashAsync() => await (await Module).InvokeAsync<string>("takeHash");

    public async Task<string?> UploadAvatarAsync(ElementReference input)
        => await (await Module).InvokeAsync<string?>("uploadAvatar", input);

    public async Task<string?> PreviewPictureAsync(ElementReference input, string? previous)
        => await (await Module).InvokeAsync<string?>("previewPicture", input, previous);

    public async Task FocusAsync(ElementReference element) => await (await Module).InvokeVoidAsync("focus", element);

    /// <summary>Ids of the boards with changes made offline that are not sent yet.</summary>
    public async Task<int[]> UnsentBoardsAsync()
    {
        try
        {
            return await (await Module).InvokeAsync<int[]>("unsentBoards");
        }
        catch (JSException)
        {
            return [];
        }
    }

    /// <summary>Removes what the device kept for offline use.</summary>
    public async Task ClearOfflineAsync()
    {
        try
        {
            await (await Module).InvokeVoidAsync("clearOffline");
        }
        catch (JSException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is null) return;
        try { await (await _module).DisposeAsync(); } catch (JSException) { } catch (JSDisconnectedException) { }
    }
}

public static class Words
{
    /// <summary>"gerade eben", "vor 5 Minuten", "gestern", "vor 3 Tagen", "12.03.2026".</summary>
    public static string Ago(DateTime utc, DateTime nowUtc)
    {
        var span = nowUtc - utc;
        if (span < TimeSpan.FromMinutes(1)) return "gerade eben";
        if (span < TimeSpan.FromMinutes(2)) return "vor einer Minute";
        if (span < TimeSpan.FromHours(1)) return $"vor {(int)span.TotalMinutes} Minuten";
        if (span < TimeSpan.FromHours(2)) return "vor einer Stunde";
        var today = nowUtc.ToLocalTime().Date;
        var day = utc.ToLocalTime().Date;
        if (day == today) return $"vor {(int)span.TotalHours} Stunden";
        var days = (today - day).Days;
        if (days == 1) return "gestern";
        if (days < 7) return $"vor {days} Tagen";
        return utc.ToLocalTime().ToString("dd.MM.yyyy");
    }

    /// <summary>"Mia ist gerade hier", "Mia und Jonas sind gerade hier", "3 sind gerade hier".</summary>
    public static string? Here(IReadOnlyList<string> names) => names.Count switch
    {
        0 => null,
        1 => $"{names[0]} ist gerade hier",
        2 => $"{names[0]} und {names[1]} sind gerade hier",
        _ => $"{names.Count} sind gerade hier",
    };
}
