using System.Net.Http.Json;
using PolicyEngine.Shared.Interfaces;
using PolicyEngine.Shared.Responses;

namespace PolicyEngine.Web.Services;

/// <summary>
/// HttpClient implementation of IDashboardService.
/// isAdmin is resolved server-side from the JWT — the API returns the
/// appropriate data based on the authenticated user's role.
/// </summary>
public class DashboardService(HttpClient http) : IDashboardService
{
    public async Task<DashboardResponse> GetDashboardAsync()
    {
        return await http.GetFromJsonAsync<DashboardResponse>("api/dashboard")
               ?? new DashboardResponse();
    }
}
