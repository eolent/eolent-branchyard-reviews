using System.Net;
using System.Threading.Tasks;

namespace Branchyard.Reviews.Tests;

/// <summary>The module starts in a host and its endpoints answer behind the permissions of its manifest.</summary>
public sealed class HostTests
{
    [Fact]
    public async Task The_module_starts_and_answers_a_person_who_may_read()
    {
        await using var host = new ReviewsApiHost();
        var response = await host.Client(ReviewsApiHost.Admin).GetAsync(new System.Uri("/api/v1/review-targets", System.UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_person_without_the_permission_is_refused()
    {
        await using var host = new ReviewsApiHost();
        var response = await host.Client(ReviewsApiHost.Nobody).GetAsync(new System.Uri("/api/v1/review-targets", System.UriKind.Relative));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
