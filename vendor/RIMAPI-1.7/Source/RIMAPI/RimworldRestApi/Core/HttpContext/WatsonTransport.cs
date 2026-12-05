#if RIMWORLD_1_7
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using RIMAPI.Core;
using WatsonWebserver;
using WatsonWebserver.Core;

namespace RIMAPI.Http
{
    /// <summary>
    /// HTTP transport for RimWorld 1.7 (Waylith, .NET 10). System.Net.HttpListener there is backed by
    /// HTTP.sys on Windows and fails with "Access denied" without a URL reservation, so RIMAPI uses
    /// Watson, which runs on its own TcpListener transport.
    /// </summary>
    public sealed class WatsonTransport : IRimApiHttpTransport
    {
        private readonly Webserver _server;
        private Action<RimApiContext> _onRequest;
        private bool _disposed;
        private bool _requested;
        private bool _retryPending;
        private DateTime _retryAt;
        private int _starts;
        private int _failures;
        private string _lastFault;

        public WatsonTransport(string serverIP, int port)
        {
            string hostname = LoopbackBinding.Host(serverIP);
            // Pass Watson a numeric loopback, never a DNS name or wildcard.
            if (hostname == "localhost")
                hostname = "127.0.0.1";
            var settings = new WebserverSettings(hostname, port, false);
            // Watson's defaults add CORS, "Connection: close" and "Host" headers to every response;
            // RIMAPI writes its own CORS headers, so start from an empty set.
            settings.Headers.DefaultHeaders = new Dictionary<string, string>();
            settings.IO.EnableKeepAlive = true;
            _server = new Webserver(settings, HandleRequestAsync);
        }

        public void Start(Action<RimApiContext> onRequest)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(WatsonTransport));
            if (_requested)
                return;
            _onRequest = onRequest ?? throw new ArgumentNullException(nameof(onRequest));
            _server.Start();
            _starts++;
            _requested = true;
        }

        public bool IsRunning => _requested && !_disposed && _server.IsListening;

        public object Snapshot() => new
        {
            requested = _requested,
            disposed = _disposed,
            listening = IsRunning,
            accept_loop_active = IsRunning,
            starts = _starts,
            failures = _failures,
            last_fault = _lastFault,
            retry_at_utc = _retryAt,
            meaning = "Watson listener status only; not native game/director readiness."
        };

        // Called from the game-thread pump. Recovery re-arms only the listener;
        // an action that may already have executed must never be re-enqueued.
        public void Pump()
        {
            if (!_requested || _disposed || _server.IsListening)
                return;
            if (!_retryPending)
            {
                RecordFault("Watson listener stopped");
                return;
            }
            if (DateTime.UtcNow < _retryAt)
                return;
            try
            {
                _server.Start();
                _starts++;
                _retryPending = false;
            }
            catch (Exception ex)
            {
                RecordFault("Watson rebind " + ex.GetType().Name);
            }
        }

        private void RecordFault(string reason)
        {
            _failures++;
            _lastFault = $"{DateTime.UtcNow:O} {reason}";
            _retryPending = true;
            _retryAt = DateTime.UtcNow.AddSeconds(1);
            Verse.Log.Warning("[RIMAPI] transport " + _lastFault);
        }

        /// <summary>
        /// Watson keeps the connection open only while this handler runs, so hand the request to
        /// RIMAPI's main-thread queue and wait until RIMAPI finishes the response.
        /// </summary>
        private async Task HandleRequestAsync(HttpContextBase ctx)
        {
            var context = new WatsonApiContext(ctx);
            _onRequest(context);
            await context.Response.Completion.ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _requested = false;
            try
            {
                if (_server.IsListening)
                    _server.Stop();
            }
            catch (Exception ex)
            {
                LogApi.Error($"Error stopping Watson server - {ex.Message}");
            }
            finally
            {
                _server.Dispose();
            }
        }

        private sealed class WatsonApiContext : RimApiContext
        {
            private readonly WatsonRequest _request;
            private readonly WatsonResponse _response;

            public WatsonApiContext(HttpContextBase ctx)
            {
                _request = new WatsonRequest(ctx.Request);
                _response = new WatsonResponse(ctx);
            }

            public override RimApiRequest Request => _request;
            public override RimApiResponse Response => _response;
        }

        private sealed class WatsonRequest : RimApiRequest
        {
            private readonly HttpRequestBase _request;
            private readonly Uri _url;

            public WatsonRequest(HttpRequestBase request)
            {
                _request = request;
                _url = request.Url.Uri;
                if (_url == null)
                {
                    var host = request.Headers?["Host"];
                    _url = new Uri(
                        $"http://{(string.IsNullOrEmpty(host) ? "localhost" : host)}{request.Url.RawWithQuery}"
                    );
                }
            }

            public override string HttpMethod => _request.MethodRaw?.ToUpperInvariant() ?? _request.Method.ToString();
            public override Uri Url => _url;
            public override NameValueCollection QueryString => _request.Query.Elements;
            public override NameValueCollection Headers => _request.Headers;
            public override bool HasEntityBody => _request.ContentLength > 0 || _request.ChunkedTransfer;

            public override async Task<byte[]> ReadBodyBytesAsync()
            {
                // Watson's Data is the raw connection stream; ReadBodyAsync honours
                // Content-Length and decodes chunked bodies
                return await _request.ReadBodyAsync().ConfigureAwait(false) ?? Array.Empty<byte>();
            }

            public override Encoding ContentEncoding
            {
                get
                {
                    var contentType = _request.ContentType;
                    var index = contentType?.IndexOf("charset=", StringComparison.OrdinalIgnoreCase) ?? -1;
                    if (index < 0)
                        return Encoding.UTF8;
                    try
                    {
                        var charset = contentType.Substring(index + 8).Split(';')[0].Trim().Trim('"');
                        return Encoding.GetEncoding(charset);
                    }
                    catch (ArgumentException)
                    {
                        return Encoding.UTF8;
                    }
                }
            }
        }

        private sealed class WatsonResponse : RimApiResponse
        {
            private readonly HttpContextBase _ctx;
            private HttpResponseBase Response => _ctx.Response;

            public WatsonResponse(HttpContextBase ctx)
            {
                _ctx = ctx;
            }

            public override int StatusCode
            {
                get => Response.StatusCode;
                set => Response.StatusCode = value;
            }

            // Watson derives the reason phrase from StatusCode
            public override string StatusDescription
            {
                get => Response.StatusDescription;
                set { }
            }

            public override string ContentType
            {
                get => Response.ContentType;
                set => Response.ContentType = value;
            }

            public override NameValueCollection Headers => Response.Headers;

            public override bool SendChunked
            {
                get => Response.ChunkedTransfer;
                set => Response.ChunkedTransfer = value;
            }

            public override async Task SendAsync(byte[] body)
            {
                BeginSend();
                try
                {
                    if (!await Response.Send(body).ConfigureAwait(false))
                        throw new IOException("Failed to send response; the client may have disconnected.");
                    MarkCompleted();
                }
                catch
                {
                    Abort();
                    throw;
                }
            }

            public override async Task WriteChunkAsync(byte[] chunk)
            {
                BeginChunk();
                if (!await Response.SendChunk(chunk, false).ConfigureAwait(false))
                    throw new IOException("Failed to send chunk; the client may have disconnected.");
            }

            public override void Close()
            {
                if (!BeginClose())
                    return;
                _ = FinishAsync();
            }

            private async Task FinishAsync()
            {
                try
                {
                    if (!Response.ResponseSent || Response.ChunkedTransfer)
                    {
                        var sent = Response.ChunkedTransfer
                            ? await Response.SendChunk(Array.Empty<byte>(), true).ConfigureAwait(false)
                            : await Response.Send().ConfigureAwait(false);
                        if (!sent)
                            throw new IOException("Watson failed to finish the response.");
                    }
                    MarkCompleted();
                }
                catch (Exception ex)
                {
                    LogApi.Warning($"Watson response close failed: {ex.GetType().Name}");
                    Abort();
                }
            }

            public override void Abort()
            {
                if (!BeginAbort())
                    return;
                try
                {
                    _ctx.TokenSource?.Cancel();
                }
                catch (Exception ex)
                {
                    LogApi.Warning($"Watson response abort failed: {ex.GetType().Name}");
                }
                finally
                {
                    MarkCompleted();
                }
            }
        }
    }
}
#endif
