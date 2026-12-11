// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Photino.NET;
using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using System.Threading;
using System.Threading.Tasks;

namespace Photino.Blazor
{
    public class PhotinoWebViewManager : WebViewManager
    {
        private readonly PhotinoWindow _window;
        private readonly Channel<(ulong Document, string Message)> _channel;
        private readonly Uri _appBaseUri;
        private ulong _document;
        private readonly Task _messagePump;
        private readonly EventHandler<string> _messageHandler;

        // On Windows, we can't use a custom scheme to host the initial HTML,
        // because webview2 won't let you do top-level navigation to such a URL.
        // On Linux/Mac, we must use a custom scheme, because their webviews
        // don't have a way to intercept http:// scheme requests.
        public static readonly string BlazorAppScheme = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? "http"
            : "app";

        public static readonly string AppBaseUri = $"{BlazorAppScheme}://localhost/";

        public PhotinoWebViewManager(PhotinoWindow window, IServiceProvider provider, Dispatcher dispatcher,
            IFileProvider fileProvider, JSComponentConfigurationStore jsComponents, IOptions<PhotinoBlazorAppConfiguration> config)
            : base(provider, dispatcher, config.Value.AppBaseUri, fileProvider, jsComponents, config.Value.HostPage)
        {
            _window = window ?? throw new ArgumentNullException(nameof(window));

            _appBaseUri = config.Value.AppBaseUri;

            _messageHandler = (_, message) =>
            {
                var source = Marshal.PtrToStringUTF8(Photino_GetCurrentWebMessageSource_v1());
                if (IsApplicationOrigin(_appBaseUri, source))
                {
                    if (OperatingSystem.IsWindows())
                        Volatile.Write(ref _document, Photino_GetDocumentId_win32_v1(_window.WindowHandle));
                    MessageReceived(_appBaseUri, message);
                }
            };

            //Create channel and start reader
            _channel = Channel.CreateUnbounded<(ulong Document, string Message)>(new UnboundedChannelOptions() { SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = false });
            _messagePump = Task.Run(PumpMessagesAsync);
            _window.WebMessageReceived += _messageHandler;
        }

        internal static bool IsApplicationOrigin(Uri appBase, string source) =>
            Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && uri.Host.Length > 0 && uri.Scheme == appBase.Scheme
            && uri.IdnHost == appBase.IdnHost && uri.Port == appBase.Port;

        [DllImport("Photino.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr Photino_GetCurrentWebMessageSource_v1();

        [DllImport("Photino.Native", CallingConvention = CallingConvention.Cdecl)]
        private static extern ulong Photino_GetDocumentId_win32_v1(IntPtr hwnd);

        [DllImport("Photino.Native", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern void Photino_SendDocumentMessage_win32_v1(IntPtr hwnd, ulong document, [MarshalAs(UnmanagedType.LPUTF8Str)] string message);

        internal static void RequireMessageSourceSupport()
        {
            try
            {
                Photino_GetCurrentWebMessageSource_v1();
                if (OperatingSystem.IsWindows()) Photino_GetDocumentId_win32_v1(IntPtr.Zero);
            }
            catch (EntryPointNotFoundException ex)
            {
                throw new NotSupportedException("Photino.Blazor requires a Photino.Native build with verified web message sources (v1).", ex);
            }
        }

        public Stream HandleWebRequest(object sender, string schema, string url, out string contentType)
        {
            if (TryGetWebResource(url, out _, out var content, out var headers))
            {
                headers.TryGetValue("Content-Type", out contentType);
                return content;
            }

            contentType = null;
            return null;
        }

        internal bool TryGetWebResource(string url, out int statusCode, out Stream content,
            out IDictionary<string, string> headers)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && _appBaseUri.IsBaseOf(uri))
            {
                var path = uri.LocalPath;
                var hasFileExtension = path.LastIndexOf('.') > path.LastIndexOf('/');
                return TryGetResponseContent(uri.GetLeftPart(UriPartial.Path), !hasFileExtension,
                    out statusCode, out _, out content, out headers);
            }

            statusCode = 0;
            content = null;
            headers = null;
            return false;
        }

        protected override void NavigateCore(Uri absoluteUri)
        {
            _window.Load(absoluteUri);
        }

        protected override void SendMessage(string message)
        {
            if (!_channel.Writer.TryWrite((Volatile.Read(ref _document), message)))
                throw new ObjectDisposedException(nameof(PhotinoWebViewManager));
        }

        private async Task PumpMessagesAsync()
        {
            try
            {
                await foreach (var message in _channel.Reader.ReadAllAsync())
                {
                    if (OperatingSystem.IsWindows())
                        _window.Invoke(() => Photino_SendDocumentMessage_win32_v1(_window.WindowHandle, message.Document, message.Message));
                    else
                        _window.SendWebMessage(message.Message);
                }
            }
            catch (ObjectDisposedException) when (OperatingSystem.IsWindows())
            {
                // The native window closed while a send was waiting for its UI thread.
            }
            finally
            {
                _channel.Writer.TryComplete();
            }
        }

        internal void CompleteMessages()
        {
            _window.WebMessageReceived -= _messageHandler;
            _channel.Writer.TryComplete();
        }

        protected override async ValueTask DisposeAsyncCore()
        {
            CompleteMessages();
            try
            {
                await _messagePump.ConfigureAwait(false);
            }
            finally
            {
                await base.DisposeAsyncCore().ConfigureAwait(false);
            }
        }
    }
}
