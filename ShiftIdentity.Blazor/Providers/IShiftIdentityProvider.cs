using ShiftSoftware.ShiftEntity.Model;
using ShiftSoftware.ShiftIdentity.Core.DTOs.User;
using System.Threading.Tasks;

namespace ShiftSoftware.ShiftIdentity.Blazor.Providers;

public interface IShiftIdentityProvider
{
    public Task<HttpResponse<ShiftEntityResponse<UserDataDTO?>?>> GetUserDataAsync(string baseUrl);
    public Task<HttpResponse<ShiftEntityResponse<UserDataDTO?>?>> UpdateUserDataAsync(string baseUrl, UserDataDTO dto);
}
