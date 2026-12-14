using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Scope = ExecutionScope.MethodLevel)]

namespace Photino.Blazor.Tests;

[TestClass]
public class LocalHttpTests
{
    [TestMethod]
    [DataRow("http://localhost:80/page", true)]
    [DataRow("http://other.test/", false)]
    [DataRow("http://localhost.other.test/", false)]
    [DataRow("https://localhost/", false)]
    [DataRow("http://localhost:8080/", false)]
    [DataRow("null", false)]
    [DataRow(null, false)]
    public void OnlyTheConfiguredOriginCanDispatch(string source, bool allowed)
    {
        Uri.TryCreate(source, UriKind.Absolute, out var uri);
        Assert.AreEqual(allowed, PhotinoWebViewManager.IsApplicationOrigin(new Uri("http://localhost/"), uri));
    }

    [TestMethod]
    public async Task ScopedClientsServeConfiguredBaseUriAndPreserveStatus()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "example.txt"), "hello");
            var builder = PhotinoBlazorAppBuilder.CreateDefault(new PhysicalFileProvider(root.FullName));
            builder.Services.AddLogging();
            var baseUri = new Uri($"{PhotinoWebViewManager.BlazorAppScheme}://localhost/application/");
            builder.Services.Configure<PhotinoBlazorAppConfiguration>(options => options.AppBaseUri = baseUri);
            var app = builder.Build();
            await using var provider = (ServiceProvider)app.Services;
            using (var first = provider.CreateScope())
            {
                var client = first.ServiceProvider.GetRequiredService<HttpClient>();
                Assert.AreEqual(baseUri, client.BaseAddress);
                Assert.AreEqual("hello", await client.GetStringAsync("example.txt?v=1"));
            }
            using var second = provider.CreateScope();
            var nextClient = second.ServiceProvider.GetRequiredService<HttpClient>();
            using var missing = await nextClient.GetAsync("absent.txt");
            Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
            using var head = new HttpRequestMessage(HttpMethod.Head, "example.txt");
            using var response = await nextClient.SendAsync(head);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
            Assert.AreEqual("", await response.Content.ReadAsStringAsync());
        }
        finally { root.Delete(true); }
    }
}
