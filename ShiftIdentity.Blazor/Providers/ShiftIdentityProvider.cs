using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using System.Net.Http.Json;

namespace ShiftSoftware.ShiftIdentity.Blazor.Providers;

internal class ShiftIdentityProvider : IShiftIdentityProvider
{
    private readonly HttpClient http;

    public ShiftIdentityProvider(HttpClient http)
    {
        this.http = http;
    }

    public async Task<HttpResponse<ShiftEntityResponse<UserDataDTO?>?>> GetUserDataAsync(string baseUrl)
    {
        var url = $"{(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/")}UserManager/UserData";
        using var response = await http.GetAsync(url);

        return new HttpResponse<ShiftEntityResponse<UserDataDTO?>?>
            ((await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDataDTO>>())!, response.StatusCode);
    }

    public async Task<HttpResponse<ShiftEntityResponse<UserDataDTO?>?>> UpdateUserDataAsync(string baseUrl, UserDataDTO dto)
    {
        var url = $"{(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/")}UserManager/UserData";
        using var response = await http.PutAsJsonAsync(url, dto);

        return new HttpResponse<ShiftEntityResponse<UserDataDTO?>?>
            ((await response.Content.ReadFromJsonAsync<ShiftEntityResponse<UserDataDTO>>())!, response.StatusCode);
    }
}
