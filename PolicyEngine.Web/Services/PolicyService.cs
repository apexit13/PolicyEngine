using System.Net.Http.Json;
using PolicyEngine.Shared.Interfaces;
using PolicyEngine.Shared.Requests;
using PolicyEngine.Shared.Responses;

namespace PolicyEngine.Web.Services;

/// <summary>
/// Wraps all API calls to PolicyEngine.Api.
/// The HttpClient is pre-configured in Program.cs to attach the Auth0
/// bearer token on every request automatically.
/// </summary>
public class PolicyService(HttpClient http) : IPolicyService
{
    public async Task<List<PolicyResponse>> GetPoliciesAsync()
    {
        return await http.GetFromJsonAsync<List<PolicyResponse>>("api/policies")
               ?? [];
    }

    public async Task<PolicyResponse?> GetPolicyAsync(Guid id)
    {
        return await http.GetFromJsonAsync<PolicyResponse>($"api/policies/{id}");
    }

    public async Task<PolicyResponse?> CreatePolicyAsync(CreatePolicyRequest request)
    {
        var response = await http.PostAsJsonAsync("api/policies", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PolicyResponse>();
    }

    public async Task<PolicyResponse?> UpdatePolicyAsync(Guid id, UpdatePolicyRequest request)
    {
        var response = await http.PutAsJsonAsync($"api/policies/{id}", request);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PolicyResponse>();
    }

    public async Task ToggleActiveAsync(Guid id)
    {
        var response = await http.PatchAsync($"api/policies/{id}/toggle", null);
        response.EnsureSuccessStatusCode();
    }

    public async Task DeletePolicyAsync(Guid id)
    {
        var response = await http.DeleteAsync($"api/policies/{id}");
        response.EnsureSuccessStatusCode();
    }
}
