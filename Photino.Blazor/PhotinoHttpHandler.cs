using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Photino.Blazor
{
    public class PhotinoHttpHandler : DelegatingHandler
    {
        private readonly PhotinoBlazorApp app;

        //use this constructor if a handler is registered in DI to inject dependencies
        public PhotinoHttpHandler(PhotinoBlazorApp app) : this(app, null)
        {
        }

        //Use this constructor if a handler is created manually.
        //Otherwise, use DelegatingHandler.InnerHandler public property to set the next handler.
        public PhotinoHttpHandler(PhotinoBlazorApp app, HttpMessageHandler innerHandler)
        {
            this.app = app;

            //the last (inner) handler in the pipeline should be a "real" handler.
            //To make a HTTP request, create a HttpClientHandler instance.
            InnerHandler = innerHandler ?? new HttpClientHandler();
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((request.Method == HttpMethod.Get || request.Method == HttpMethod.Head)
                && app.WindowManager.TryGetWebResource(request.RequestUri.AbsoluteUri,
                    out var statusCode, out var content, out var headers))
            {
                if (request.Method == HttpMethod.Head)
                {
                    content?.Dispose();
                    content = null;
                }
                var response = new HttpResponseMessage((HttpStatusCode)statusCode)
                {
                    RequestMessage = request,
                    Content = new StreamContent(content ?? Stream.Null)
                };
                foreach (var header in headers)
                {
                    if (!response.Headers.TryAddWithoutValidation(header.Key, header.Value))
                        response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
                return response;
            }

            return await base.SendAsync(request, cancellationToken);
        }
    }
}
