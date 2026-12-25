using System.Net;
using System.Net.Http;
using System.Net.Http.Json;

namespace YoloStudio.Services;

internal static class UpdateStats
{
    internal static async Task SendAsync(string id, CancellationToken token, HttpMessageHandler? transport = null)
    {
        try
        {
            using var client = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(6)
            };
            client.DefaultRequestHeaders.Add("X-YH-Stats", "1");
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"YoloHelper/{UpdateService.CurrentVersion}");
            var body = new { op = "updated", version = $"v{UpdateService.CurrentVersion}", id };
            // A GitHub release can precede the matching update site deployment.
            foreach (var delay in new[] { 0, 60, 240 })
            {
                await Task.Delay(TimeSpan.FromSeconds(delay), token).ConfigureAwait(false);
                using var response = await client.PostAsJsonAsync(UpdateService.UpdateWebsite + "api/stats", body, token)
                    .ConfigureAwait(false);
                if (response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Conflict or HttpStatusCode.ServiceUnavailable)) return;
            }
        }
        catch (Exception) { /* Optional reporting remains best effort, with no disk queue. */ }
    }
}
